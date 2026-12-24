using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Events;
using SuperAdmin.Rbac.Management;
using SuperAdmin.Rbac.Manuals;
using SuperAdmin.Rbac.Menu;
using SuperAdmin.Rbac.OperationLog;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.Tests;

public sealed class PanelSettingsTests
{
    [Fact]
    public async Task Choices_win_over_the_options_until_they_are_cleared()
    {
        var events = new RecordingEvents();
        await using var t = new TestServices(
            o =>
            {
                o.Title = "From options";
                o.Manual.Language = ManualLanguage.Bangla;
            },
            s => s.AddSingleton<ISuperAdminEvents>(events));
        await t.InitializeAsync();
        var settings = t.Provider.GetRequiredService<IPanelSettings>();

        var before = await settings.GetAsync();
        Assert.Equal("From options", before.Title);
        Assert.False(before.HasOwnTitle);
        Assert.Equal(ManualLanguage.Bangla, before.ManualLanguage);
        Assert.Null(before.OperationLog);

        await settings.SaveAsync(AccessSnapshot.System, new PanelSettingsInput
        {
            Title = "  Acme  ",
            TwoFactor = TwoFactorMode.Required,
            OperationLog = OperationLogCoverage.All,
            ShowManual = false,
            ManualLanguage = ManualLanguage.Both,
            HiddenManuals = { "auth/users", "auth/users", "" },
        });
        var after = await settings.GetAsync();
        Assert.Equal("Acme", after.Title);
        Assert.True(after.HasOwnTitle);
        Assert.Equal(TwoFactorMode.Required, after.TwoFactor);
        Assert.Equal(OperationLogCoverage.All, after.OperationLog);
        Assert.False(after.ShowManual);
        Assert.Equal(ManualLanguage.Both, after.ManualLanguage);
        Assert.Equal("auth/users", Assert.Single(after.HiddenManuals));
        Assert.Equal("Acme", settings.Current.Title);
        Assert.Single(events.Events.OfType<PanelSettingsChangedEvent>());

        await settings.SaveAsync(AccessSnapshot.System, new PanelSettingsInput());
        Assert.Equal("From options", (await settings.GetAsync()).Title);
        await using var db = await t.Provider.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync();
        Assert.False(await db.Settings.AnyAsync(s => s.Key.StartsWith("panel.") && s.Key != "panel.hierarchy"));
    }

    [Fact]
    public async Task Values_that_cannot_work_are_refused_or_ignored()
    {
        await using var t = new TestServices(o => o.UI.Pages = SuperAdminPages.Management);
        await t.InitializeAsync();
        var settings = t.Provider.GetRequiredService<IPanelSettings>();

        await Assert.ThrowsAsync<SuperAdminValidationException>(() =>
            settings.SaveAsync(AccessSnapshot.System, new PanelSettingsInput { Title = new string('x', 61) }));
        await Assert.ThrowsAsync<SuperAdminValidationException>(() =>
            settings.SaveAsync(AccessSnapshot.System, new PanelSettingsInput { TwoFactor = TwoFactorMode.Required }));

        await using (var db = await t.Provider.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync())
        {
            db.Settings.AddRange(
                new SaSetting { Key = "panel.manual_language", Value = "7", UpdatedAt = DateTime.UtcNow },
                new SaSetting { Key = "panel.two_factor", Value = "required", UpdatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        await t.Provider.GetRequiredService<Caching.IRbacCache>().InvalidateAsync();
        var current = await settings.GetAsync();
        Assert.Equal(ManualLanguage.English, current.ManualLanguage);
        Assert.NotEqual(TwoFactorMode.Required, current.TwoFactor); // no page to set it up on: everyone would be locked out
    }

    [Fact]
    public async Task Page_saves_the_name_and_requires_two_factor_from_the_next_request()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        var client = await app.LoginAsync("admin", "Admin#12345");
        var editor = await app.LoginAsync("editor", "Editor#12345");

        var denied = await editor.GetAsync("/admin/auth/panel");
        Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode);
        Assert.StartsWith("/admin/auth/denied", denied.Headers.Location!.PathAndQuery);

        var html = await client.GetStringAsync("/admin/auth/panel");
        Assert.Contains("Default (", html);
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(client, ("Input.Title", "Acme & Co"), ("Input.HiddenManuals", "auth/roles"))).StatusCode);

        Assert.Contains("Acme &amp; Co", await app.Browser().GetStringAsync("/admin/auth/login"));
        Assert.DoesNotContain("data-manual-box", await client.GetStringAsync("/admin/auth/roles"));
        Assert.Contains("data-manual-box", await client.GetStringAsync("/admin/auth/users"));
        Assert.Matches("value=\"auth/roles\"[^>]*checked", await client.GetStringAsync("/admin/auth/panel"));

        await SaveAsync(client, ("Input.TwoFactor", "Required"));
        var posts = await editor.GetAsync("/admin/posts");
        Assert.Equal("/admin/auth/setting/two-factor", posts.Headers.Location!.OriginalString);

        static async Task<HttpResponseMessage> SaveAsync(HttpClient client, params (string Key, string Value)[] fields)
        {
            var token = SampleAppFactory.Token(await client.GetStringAsync("/admin/auth/panel"));
            return await client.PostAsync("/admin/auth/panel", new FormUrlEncodedContent(
                fields.Append(("__RequestVerificationToken", token)).Select(f => KeyValuePair.Create(f.Item1, f.Item2))));
        }
    }

    [Theory]
    [InlineData(OperationLogCoverage.All, true, true)]
    [InlineData(OperationLogCoverage.Changes, false, true)]
    [InlineData(OperationLogCoverage.Off, false, false)]
    public async Task Operation_log_follows_the_choice(OperationLogCoverage coverage, bool reads, bool changes)
    {
        var sink = new RecordingSink();
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>(), s => s.AddSingleton<IOperationLogSink>(sink));
        var client = await app.LoginAsync("admin", "Admin#12345");
        var settings = app.Services.GetRequiredService<IPanelSettings>();
        await settings.SaveAsync(AccessSnapshot.System, new PanelSettingsInput { OperationLog = coverage });
        await PostSettingAsync(client);

        // The queue keeps the order, so everything before this last request was written when it arrives.
        await settings.SaveAsync(AccessSnapshot.System, new PanelSettingsInput { OperationLog = OperationLogCoverage.All });
        await client.GetAsync("/admin/auth/routes");
        for (var i = 0; i < 100 && !Has("GET", "/admin/auth/routes"); i++)
        {
            await Task.Delay(100);
        }

        Assert.True(Has("GET", "/admin/auth/routes"));
        Assert.Equal(reads, Has("GET", "/admin/auth/setting"));
        Assert.Equal(changes, Has("POST", "/admin/auth/setting"));

        bool Has(string method, string path)
        {
            lock (sink.Entries)
            {
                return sink.Entries.Any(e => e.Method == method && e.Path == path);
            }
        }
    }

    internal static async Task PostSettingAsync(HttpClient client, string name = "Administrator") =>
        await client.PostAsync("/admin/auth/setting", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.DisplayName"] = name,
            ["__RequestVerificationToken"] = SampleAppFactory.Token(await client.GetStringAsync("/admin/auth/setting")),
        }));
}

public sealed class ManualTests : IClassFixture<SampleAppFactory>
{
    /// <summary>Targets that only some accounts or lists have.</summary>
    private static readonly string[] Conditional = { "[data-manual=\"pagination\"]", "[data-sa-recovery-codes]", "#CurrentPassword", "#Input_ParentId" };

    private readonly SampleAppFactory _app;

    public ManualTests(SampleAppFactory app) => _app = app;

    [Theory]
    [InlineData("/admin", "dashboard")]
    [InlineData("/admin/auth/setting", "auth/setting")]
    [InlineData("/admin/auth/setting/password", "auth/setting/password")]
    [InlineData("/admin/auth/setting/two-factor", "auth/setting/two-factor")]
    [InlineData("/admin/auth/users", "auth/users")]
    [InlineData("/admin/auth/users/edit", "auth/users/edit")]
    [InlineData("/admin/auth/users/edit/1", "auth/users/edit")]
    [InlineData("/admin/auth/users/details/1", "auth/users/details/{id}")]
    [InlineData("/admin/auth/roles", "auth/roles")]
    [InlineData("/admin/auth/roles/edit/2", "auth/roles/edit")]
    [InlineData("/admin/auth/permissions", "auth/permissions")]
    [InlineData("/admin/auth/permissions/edit", "auth/permissions/edit")]
    [InlineData("/admin/auth/permissions/test", "auth/permissions/test")]
    [InlineData("/admin/auth/routes", "auth/routes")]
    [InlineData("/admin/auth/menu", "auth/menu")]
    [InlineData("/admin/auth/menu/edit", "auth/menu/edit")]
    [InlineData("/admin/auth/logs", "auth/logs")]
    [InlineData("/admin/auth/history", "auth/history")]
    [InlineData("/admin/auth/panel", "auth/panel")]
    [InlineData("/admin/posts", "posts")]
    [InlineData("/admin/posts/1/edit", "posts/{id}/edit")]
    public async Task Page_has_its_manual_and_every_step_finds_its_target(string url, string key)
    {
        var client = await _app.LoginAsync("admin", "Admin#12345");
        await PanelSettingsTests.PostSettingAsync(client, "Boss"); // the change history has a row then
        CheckTargets(await client.GetStringAsync(url), key);
    }

    [Fact]
    public async Task Login_page_has_its_manual_without_links_to_the_panel()
    {
        var html = await _app.Browser().GetStringAsync("/admin/auth/login");
        CheckTargets(html, "auth/login");
        Assert.DoesNotContain("/admin/auth/panel", html);
        Assert.Contains("https://super-admin.org/dotnet/manual/login", html);
        Assert.DoesNotContain(SuperAdminDefaults.Version, html); // a visitor should not learn the version
    }

    [Fact]
    public void Every_built_in_text_has_both_languages()
    {
        foreach (var (key, _, manual) in BuiltInManuals.All())
        {
            var texts = manual.Steps.Select(s => (s.English, s.Bangla)).Concat(manual.Needs.Select(n => (n.English, n.Bangla))).Append((manual.English, manual.Bangla));
            Assert.All(texts, t => Assert.False(string.IsNullOrWhiteSpace(t.Item1) || string.IsNullOrWhiteSpace(t.Item2), key));
            Assert.NotEmpty(manual.Steps);
            Assert.NotNull(manual.Docs);
        }
    }

    [Fact]
    public async Task Language_own_manuals_and_needs_follow_the_settings_and_the_user()
    {
        await using var t = new TestServices(o =>
        {
            o.Manual.ShowProject = true;
            o.Manuals["/admin/auth/users"] = new PageManual { Title = "Our users", English = "Ask HR first.", DocsUrl = "https://example.com/users" };
            o.Manuals["posts/{id}/edit"] = new PageManual
            {
                English = "Edit it.",
                Needs = { new ManualNeed("posts", "Choose it."), new ManualNeed("auth/roles", "Roles first.") },
            };
            o.Manuals["posts/new/edit"] = new PageManual { English = "Write it." };
            o.Manuals["/reports"] = new PageManual { English = "Outside the panel." };
        });
        await t.InitializeAsync();
        await t.SeedEditorAsync();
        var manuals = t.Provider.GetRequiredService<IPageManuals>();
        var editor = (await t.Provider.GetRequiredService<IAccessService>().ResolveAsync(await t.PrincipalAsync("ed")))!;

        var own = (await manuals.FindAsync("/admin/auth/users/", editor))!;
        Assert.Equal("Ask HR first.", Assert.Single(own.Intro).Text);
        Assert.Equal("https://example.com/users", Assert.Single(own.Docs).Url);
        Assert.Null(own.SettingsPath);
        Assert.Single(manuals.Pages, p => p.Key == "auth/users");

        var edit = (await manuals.FindAsync("/admin/posts/5/edit", editor))!;
        Assert.Equal("posts/{id}/edit", edit.Key);
        Assert.Equal(new[] { "/admin/posts", null }, edit.Needs.Select(n => n.Path)); // no link to a page they may not open
        Assert.Equal("Write it.", (await manuals.FindAsync("/admin/posts/new/edit", editor))!.Intro[0].Text);
        Assert.NotNull(await manuals.FindAsync("/reports", null));
        Assert.Null(await manuals.FindAsync("/admin/reports", editor));

        var settings = t.Provider.GetRequiredService<IPanelSettings>();
        await settings.SaveAsync(AccessSnapshot.System, new PanelSettingsInput { ManualLanguage = ManualLanguage.Both });
        var both = (await manuals.FindAsync("/admin/auth/roles", AccessSnapshot.System))!;
        Assert.Equal(new[] { "en", "bn" }, both.Intro.Select(x => x.Lang));
        Assert.Equal(new[] { "https://super-admin.org/dotnet/manual/roles", "https://super-admin.org/bn/dotnet/manual/roles" }, both.Docs.Select(d => d.Url));

        await settings.SaveAsync(AccessSnapshot.System, new PanelSettingsInput { ManualLanguage = ManualLanguage.Bangla });
        Assert.Equal("bn", Assert.Single((await manuals.FindAsync("/admin/auth/roles", editor))!.Intro).Lang);
        Assert.Equal("en", Assert.Single((await manuals.FindAsync("/admin/auth/users", editor))!.Intro).Lang); // no Bangla text: the English one

        await settings.SaveAsync(AccessSnapshot.System, new PanelSettingsInput { ShowManual = false });
        Assert.Null(await manuals.FindAsync("/admin/auth/roles", editor));
    }

    private static void CheckTargets(string html, string key)
    {
        Assert.Contains($"data-manual-page=\"{key}\"", html);
        var page = html[..html.IndexOf("data-manual-box", StringComparison.Ordinal)];
        var targets = Regex.Matches(html, "data-manual-step=\"([^\"]*)\"").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).Where(s => s.Length > 0).ToList();
        Assert.NotEmpty(targets);
        foreach (var target in targets.Except(Conditional))
        {
            var pattern = target switch
            {
                ['#', .. var id] => $"\\bid=\"{Regex.Escape(id)}\"",
                ['.', .. var css] => $"class=\"[^\"]*\\b{Regex.Escape(css)}\\b",
                ['[', .. var attribute, ']'] => attribute.Contains('=')
                    ? Regex.Escape(attribute.Replace('\'', '"'))
                    : $"\\b{Regex.Escape(attribute)}\\b",
                _ => throw new InvalidOperationException("Unexpected selector " + target),
            };
            Assert.True(Regex.IsMatch(page, pattern), $"{key}: nothing on the page matches {target}");
        }
    }
}

public sealed class MenuOrderTests
{
    [Fact]
    public async Task Whole_tree_is_saved_and_incomplete_orders_are_refused()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        var client = await app.LoginAsync("admin", "Admin#12345");
        var factory = app.Services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>();
        List<SaMenu> menus;
        await using (var db = await factory.CreateDbContextAsync())
        {
            menus = await db.Menus.OrderBy(m => m.SortOrder).ToListAsync();
        }

        var posts = menus.Single(m => m.Title == "Posts");
        var content = menus.Single(m => m.Title == "Content");
        Assert.Equal(content.Id, posts.ParentId);

        // "Posts" to the top level and first, everything else under it as it was.
        var tree = new List<object> { new { id = posts.Id } };
        tree.AddRange(menus.Where(m => m.ParentId is null).Select(Node));
        Assert.Contains("Menu order saved.", await OrderAsync(JsonSerializer.Serialize(tree)));
        await using (var db = await factory.CreateDbContextAsync())
        {
            var moved = await db.Menus.SingleAsync(m => m.Id == posts.Id);
            Assert.Null(moved.ParentId);
            Assert.Equal(1, moved.SortOrder);
        }

        Assert.Contains("The menu changed since", await OrderAsync(JsonSerializer.Serialize(tree.Skip(1))));
        Assert.Contains("The menu changed since", await OrderAsync(JsonSerializer.Serialize(tree.Append(new { id = posts.Id }))));
        Assert.Contains("could not be read", await OrderAsync("{"));
        Assert.Contains("could not be read", await OrderAsync(""));

        object Node(SaMenu m) => new { id = m.Id, children = menus.Where(c => c.ParentId == m.Id && c.Id != posts.Id).Select(Node).ToList() };

        async Task<string> OrderAsync(string order)
        {
            var token = SampleAppFactory.Token(await client.GetStringAsync("/admin/auth/menu"));
            var response = await client.PostAsync("/admin/auth/menu?handler=Order", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["order"] = order, ["__RequestVerificationToken"] = token,
            }));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            return await client.GetStringAsync("/admin/auth/menu");
        }
    }
}

public sealed class LogPageTests
{
    [Fact]
    public async Task Pages_filters_and_export_work_together()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?> { ["SuperAdmin:OperationLog:Enabled"] = "false" });
        var client = await app.LoginAsync("admin", "Admin#12345");
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync())
        {
            for (var i = 1; i <= 70; i++)
            {
                db.OperationLogs.Add(new SaOperationLog
                {
                    UserName = "admin", Method = i % 2 == 0 ? "POST" : "PUT", Path = $"/admin/item-{i:000}", StatusCode = 200, Ip = "10.0.0.1",
                    UserAgent = i == 70 ? "=HYPERLINK(\"http://x\")" : "Browser", CreatedAt = DateTime.UtcNow.AddMinutes(i),
                });
            }

            await db.SaveChangesAsync();
        }

        var first = await client.GetStringAsync("/admin/auth/logs");
        Assert.Contains("/admin/item-070", first);
        Assert.DoesNotContain("/admin/item-010<", first);
        var next = WebUtility.HtmlDecode(Regex.Matches(first, "class=\"page-link\" href=\"([^\"]+)\"").Last().Groups[1].Value);
        var second = await client.GetStringAsync("/admin/auth/logs" + next[next.IndexOf('?')..]);
        Assert.Contains("/admin/item-040", second);
        Assert.DoesNotContain("/admin/item-070", second);

        var filtered = await client.GetStringAsync("/admin/auth/logs?Method=POST&Path=item-07");
        Assert.Contains("/admin/item-070", filtered);
        Assert.DoesNotContain("/admin/item-069", filtered);
        var link = WebUtility.HtmlDecode(Regex.Match(filtered, "href=\"([^\"]+)\"[^>]*><i class=\"icon-download\"").Groups[1].Value);
        if (link.Length == 0)
        {
            link = WebUtility.HtmlDecode(Regex.Match(filtered, "<a[^>]*data-manual=\"export\"[^>]*href=\"([^\"]+)\"").Groups[1].Value);
        }

        var export = await client.GetAsync(link);
        Assert.Equal("text/csv", export.Content.Headers.ContentType!.MediaType);
        var rows = (await export.Content.ReadAsStringAsync()).Trim().Split('\n');
        Assert.Equal(2, rows.Length);
        Assert.Contains("/admin/item-070", rows[1]);
        Assert.Contains("\"'=HYPERLINK(\"\"http://x\"\")\"", rows[1]);

        var all = await (await client.GetAsync("/admin/auth/logs?handler=Export")).Content.ReadAsStringAsync();
        Assert.Equal(71, all.Trim().Split('\n').Length);

        var editor = await app.LoginAsync("editor", "Editor#12345");
        Assert.Equal(HttpStatusCode.Redirect, (await editor.GetAsync("/admin/auth/logs?handler=Export")).StatusCode);
    }

    [Fact]
    public async Task User_list_opens_its_second_page()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        var client = await app.LoginAsync("admin", "Admin#12345");
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync())
        {
            for (var i = 1; i <= 60; i++)
            {
                db.Users.Add(new SaUser { UserName = $"user{i:00}", NormalizedUserName = $"USER{i:00}", DisplayName = $"User {i:00}", PasswordHash = "x" });
            }

            await db.SaveChangesAsync();
        }

        var first = Names(await client.GetStringAsync("/admin/auth/users"));
        var second = Names(await client.GetStringAsync("/admin/auth/users?page=2"));
        Assert.NotEmpty(second);
        Assert.Empty(first.Intersect(second));

        static List<string> Names(string html) => Regex.Matches(html, "\\buser\\d\\d\\b").Select(m => m.Value).Distinct().ToList();
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("@x", "'@x")]
    [InlineData("-1\n", "\"'-1\n\"")]
    public void Cells_are_escaped(string? value, string expected) => Assert.Equal(expected, LogCsvResult.Cell(value));
}

public sealed class FooterTests
{
    [Fact]
    public async Task Footer_links_to_the_website_and_can_be_turned_off()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        var html = await (await app.LoginAsync("admin", "Admin#12345")).GetStringAsync("/admin/posts");
        Assert.Contains("<footer class=\"sa-footer\"><a href=\"https://super-admin.org", html);

        await using var off = new ConfiguredAppFactory(new Dictionary<string, string?> { ["SuperAdmin:UI:ShowFooter"] = "false" });
        Assert.DoesNotContain("sa-footer", await (await off.LoginAsync("admin", "Admin#12345")).GetStringAsync("/admin/posts"));
    }
}

[Collection("Console")]
public sealed class SetupCommandTests
{
    private static async Task<(string Output, int ExitCode)> RunAsync(IServiceProvider services, IEnumerable<Microsoft.AspNetCore.Routing.EndpointDataSource>? endpoints, params string[] args)
    {
        var output = new StringWriter();
        var (originalOut, originalError, originalCode) = (Console.Out, Console.Error, Environment.ExitCode);
        Console.SetOut(output);
        Console.SetError(output);
        Environment.SetEnvironmentVariable("SUPERADMIN_ADMIN_PASSWORD", "Ops#123456");
        Environment.ExitCode = 0;
        try
        {
            Assert.True(await SuperAdminCommands.RunAsync(services, args.Prepend("superadmin").ToArray(), CancellationToken.None, endpoints));
            return (output.ToString(), Environment.ExitCode);
        }
        finally
        {
            Environment.ExitCode = originalCode;
            Environment.SetEnvironmentVariable("SUPERADMIN_ADMIN_PASSWORD", null);
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    [Fact]
    public async Task Users_are_created_and_get_a_new_password()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        _ = app.Browser();
        var (output, code) = await RunAsync(app.Services, null, "create-user", "--user", "sam", "--name", "Sam Lee", "--email", "sam@example.com", "--roles", "editor");
        Assert.True(code == 0, output);
        var sam = await app.LoginAsync("sam", "Ops#123456");
        Assert.Equal(HttpStatusCode.OK, (await sam.GetAsync("/admin/posts")).StatusCode);

        (output, code) = await RunAsync(app.Services, null, "create-user", "--user", "kim", "--roles", "nope");
        Assert.Equal(1, code);
        Assert.Contains("No role 'nope'", output);
        Assert.Equal(1, (await RunAsync(app.Services, null, "create-user", "--user", "sam")).ExitCode); // the name is taken

        (output, code) = await RunAsync(app.Services, null, "reset-password", "--user", "EDITOR");
        Assert.True(code == 0, output);
        var editor = await app.LoginAsync("editor", "Ops#123456");
        Assert.Equal(HttpStatusCode.OK, (await editor.GetAsync("/admin/posts")).StatusCode); // the roles stay
        Assert.Equal(1, (await RunAsync(app.Services, null, "reset-password", "--user", "nobody")).ExitCode);
        Assert.Equal(2, (await RunAsync(app.Services, null, "what")).ExitCode);
    }

    [Fact]
    public async Task Menu_and_permissions_find_what_is_missing_once()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        _ = app.Browser();
        var endpoints = app.Services.GetServices<Microsoft.AspNetCore.Routing.EndpointDataSource>().ToList();
        var factory = app.Services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>();
        int adminGroup;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var panel = await db.Menus.SingleAsync(m => m.Url == "/admin/auth/panel");
            adminGroup = panel.ParentId!.Value;
            db.Menus.Remove(panel);
            db.Menus.Remove(await db.Menus.SingleAsync(m => m.Url == "/admin/posts"));
            db.Permissions.Remove(await db.Permissions.SingleAsync(p => p.Slug == "posts.list"));
            await db.SaveChangesAsync();
        }

        await app.Services.GetRequiredService<Caching.IRbacCache>().InvalidateAsync();
        var (output, code) = await RunAsync(app.Services, endpoints, "menu", "--dry-run");
        Assert.True(code == 0, output);
        Assert.Contains("+ Panel settings  /admin/auth/panel", output);
        Assert.Contains("+ Posts  /admin/posts", output);
        Assert.Contains("2 menu items would be added", output);

        Assert.Contains("added 2 menu items", (await RunAsync(app.Services, endpoints, "menu")).Output);
        Assert.Contains("the menu has every page", (await RunAsync(app.Services, endpoints, "menu")).Output);
        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal(adminGroup, (await db.Menus.SingleAsync(m => m.Url == "/admin/auth/panel")).ParentId);
        }

        (output, code) = await RunAsync(app.Services, endpoints, "permissions", "--dry-run");
        Assert.True(code == 0, output);
        Assert.Contains("+ posts.list  GET /admin/posts", output);
        Assert.Contains("1 permission would be added", output);
        Assert.Contains("added 1 permission.", (await RunAsync(app.Services, endpoints, "permissions")).Output);
        Assert.Contains("no permissions to add", (await RunAsync(app.Services, endpoints, "permissions")).Output);

        (output, code) = await RunAsync(app.Services, null, "menu");
        Assert.Equal(1, code);
        Assert.Contains("call RunSuperAdminCommandAsync(args) after", output);
    }

    [Theory]
    [InlineData("/admin", "ANY", false, "dashboard")]
    [InlineData("/admin/reports", "GET,POST", false, "reports.list")] // a Blazor page
    [InlineData("/admin/reports/{id}", "GET,POST", true, "reports.view")]
    [InlineData("/admin/posts", "POST", false, "posts.create")]
    [InlineData("/admin/posts/{id}", "PUT", true, "posts.edit")]
    [InlineData("/admin/posts/{id}", "DELETE", true, "posts.delete")]
    [InlineData("/admin/Blog Posts/{id}/publish", "POST", true, "blog-posts.publish")]
    [InlineData("/admin/reports", "ANY", false, "reports.list")]
    public async Task Permission_names_come_from_the_path_and_the_methods(string pattern, string methods, bool parameters, string slug)
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        _ = app.Browser();
        var discovery = app.Services.GetRequiredService<Discovery.RouteDiscoveryService>();
        Assert.Equal(slug, discovery.Suggest(new Discovery.EndpointInfo(pattern, methods, "", false, false, parameters, Array.Empty<string>())).Slug);
    }

    [Fact]
    public async Task A_seed_file_rebuilds_the_panel_in_another_database_and_changes_nothing_that_is_there()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sa-seed-{Guid.NewGuid():N}.json");
        try
        {
            await using (var from = new TestServices())
            {
                await from.InitializeAsync();
                await from.SeedEditorAsync();
                using var scope = from.Provider.CreateScope();
                var menu = scope.ServiceProvider.GetRequiredService<MenuAdminService>();
                await menu.CreateAsync(AccessSnapshot.System, new MenuInput { Title = "রিপোর্ট", Url = "/admin/reports", IsActive = false });
                Assert.Contains("password hashes", (await RunAsync(from.Provider, null, "export-seed", "--output", path, "--users")).Output);
                Assert.DoesNotContain("passwordHash", (await RunAsync(from.Provider, null, "export-seed")).Output);
            }

            Assert.Contains("রিপোর্ট", await File.ReadAllTextAsync(path));

            await using var to = new TestServices(o => o.Title = "Target");
            await to.InitializeAsync();
            await using (var db = await to.Provider.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync())
            {
                (await db.Permissions.SingleAsync(p => p.Slug == "dashboard")).Name = "Home";
                await db.SaveChangesAsync();
            }

            var (output, code) = await RunAsync(to.Provider, null, "import-seed", "--file", path);
            Assert.True(code == 0, output);
            Assert.Contains("+ role editor", output);
            Assert.Contains("+ user ed", output);
            Assert.Contains("the database has every row", (await RunAsync(to.Provider, null, "import-seed", "--file", path)).Output);

            await using (var db = await to.Provider.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync())
            {
                Assert.Equal("Home", (await db.Permissions.SingleAsync(p => p.Slug == "dashboard")).Name);
                var posts = await db.Menus.Include(m => m.Parent).SingleAsync(m => m.Url == "/admin/posts");
                Assert.Equal("Content", posts.Parent!.Title);
                Assert.False((await db.Menus.SingleAsync(m => m.Url == "/admin/reports")).IsActive);
            }

            var editor = (await to.Provider.GetRequiredService<IAccessService>().ResolveAsync(await to.PrincipalAsync("ed")))!;
            Assert.True(await to.Provider.GetRequiredService<IAccessService>().CanAccessUrlAsync(editor, "POST", "/admin/posts/3/edit"));

            await File.WriteAllTextAsync(path, """{"roles":[{"slug":"x","name":"X","permissions":["gone"]}]}""");
            (output, code) = await RunAsync(to.Provider, null, "import-seed", "--file", path);
            Assert.Equal(1, code);
            Assert.Contains("uses the permission 'gone'", output);
            await File.WriteAllTextAsync(path, "{");
            Assert.Equal(1, (await RunAsync(to.Provider, null, "import-seed", "--file", path)).ExitCode);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
