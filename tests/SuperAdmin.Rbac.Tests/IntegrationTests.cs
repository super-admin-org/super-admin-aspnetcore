using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.Tests;

/// <summary>Runs the sample app in memory on a fresh SQLite file.</summary>
public class SampleAppFactory : WebApplicationFactory<Program>
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"sa-test-{Guid.NewGuid():N}.db");
    private readonly IReadOnlyDictionary<string, string?> _settings;
    private readonly Action<IServiceCollection>? _services;

    public SampleAppFactory()
        : this(new Dictionary<string, string?>())
    {
    }

    /// <summary>Extra configuration keys (they win over the defaults below) and test service overrides.</summary>
    protected SampleAppFactory(IReadOnlyDictionary<string, string?> settings, Action<IServiceCollection>? services = null)
    {
        _settings = settings;
        _services = services;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:SuperAdmin", $"Data Source={_dbPath}");
        builder.UseSetting("SuperAdmin:Seed:AdminPassword", "Admin#12345");
        builder.UseSetting("SuperAdmin:Seed:ForcePasswordChange", "false");
        builder.UseSetting("SuperAdmin:Auth:LoginPermitLimit", "1000");
        builder.UseSetting("SuperAdmin:Cache:VersionCheckSeconds", "0");
        foreach (var (key, value) in _settings)
        {
            builder.UseSetting(key, value);
        }

        if (_services is not null)
        {
            builder.ConfigureTestServices(_services);
        }
    }

    public HttpClient Browser() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    public async Task<HttpClient> LoginAsync(string user, string password)
    {
        var client = Browser();
        var response = await PostLoginAsync(client, user, password);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return client;
    }

    public static async Task<HttpResponseMessage> PostLoginAsync(HttpClient client, string user, string password)
    {
        var page = await client.GetStringAsync("/admin/auth/login");
        var token = Token(page);
        return await client.PostAsync("/admin/auth/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = user,
            ["Password"] = password,
            ["__RequestVerificationToken"] = token,
        }));
    }

    public static string Token(string html) =>
        Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            File.Delete(_dbPath);
        }
        catch (IOException)
        {
        }
    }
}

public sealed class IntegrationTests : IClassFixture<SampleAppFactory>
{
    private readonly SampleAppFactory _app;

    public IntegrationTests(SampleAppFactory app) => _app = app;

    [Fact]
    public async Task Public_page_is_not_protected()
    {
        var response = await _app.Browser().GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Anonymous_html_request_redirects_to_login()
    {
        var response = await _app.Browser().GetAsync("/admin/posts");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/admin/auth/login", response.Headers.Location!.PathAndQuery);
        Assert.Contains("returnUrl=%2Fadmin%2Fposts", response.Headers.Location!.Query);
    }

    [Fact]
    public async Task Anonymous_api_request_gets_401()
    {
        var response = await _app.Browser().GetAsync("/admin/api/me");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_page_and_static_assets_are_public()
    {
        var client = _app.Browser();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/auth/login")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/_content/SuperAdmin.Rbac/superadmin.js")).StatusCode);
    }

    [Fact]
    public async Task Wrong_password_is_rejected_with_generic_message()
    {
        var response = await SampleAppFactory.PostLoginAsync(_app.Browser(), "admin", "wrong-password");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("do not match our records", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Super_admin_can_open_every_admin_page()
    {
        var client = await _app.LoginAsync("admin", "Admin#12345");
        foreach (var url in new[]
                 {
                     "/admin", "/admin/auth/users", "/admin/auth/users/edit", "/admin/auth/users/details/1","/admin/auth/roles",
                     "/admin/auth/roles/edit/1", "/admin/auth/permissions", "/admin/auth/permissions/edit",
                     "/admin/auth/permissions/test?method=GET&path=/admin/posts", "/admin/auth/menu", "/admin/auth/menu/edit",
                     "/admin/auth/routes", "/admin/auth/logs", "/admin/auth/setting", "/admin/auth/setting/password", "/admin/auth/panel", "/admin/posts",
                 })
        {
            var response = await client.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url} returned {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task Editor_gets_only_granted_urls_and_menu_items()
    {
        var client = await _app.LoginAsync("editor", "Editor#12345");

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/posts")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/posts/1/edit")).StatusCode);

        var denied = await client.GetAsync("/admin/auth/users");
        Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode);
        Assert.StartsWith("/admin/auth/denied", denied.Headers.Location!.PathAndQuery);

        var menu = await client.GetStringAsync("/admin/api/me/menu");
        Assert.Contains("\"Posts\"", menu);
        Assert.DoesNotContain("\"Users\"", menu);
        Assert.DoesNotContain("\"Admin\"", menu); // group hidden: no visible children

        var page = await client.GetStringAsync("/admin/posts");
        Assert.Contains("/admin/posts/1/edit", page);      // sa-hide-if-denied keeps the allowed link
        Assert.Contains(">Publish<", page);                // <sa-can permission="posts.publish">
        Assert.DoesNotContain(">Delete<", page);           // <sa-can url=".../delete"> hidden
    }

    [Fact]
    public async Task Menu_switch_hides_an_item_from_everyone_and_keeps_its_page_open()
    {
        var admin = await _app.LoginAsync("admin", "Admin#12345");
        var editor = await _app.LoginAsync("editor", "Editor#12345");
        Dictionary<string, int> ids;
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>();
            ids = await db.Menus.ToDictionaryAsync(m => m.Title, m => m.Id);
        }

        async Task<Uri> PostAsync(HttpClient client, string title, bool active)
        {
            var token = SampleAppFactory.Token(await client.GetStringAsync("/admin"));
            var response = await client.PostAsync($"/admin/auth/menu?handler=Active&id={ids[title]}&active={active}",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            return response.Headers.Location!;
        }

        async Task<string> SwitchAsync(string title, bool active) =>
            WebUtility.HtmlDecode(await admin.GetStringAsync(await PostAsync(admin, title, active)));

        try
        {
            var page = await SwitchAsync("Posts", false);
            Assert.Contains("\"Posts\" is hidden from the menu for everyone.", page);
            Assert.Contains("aria-checked=\"false\" aria-label=\"Show Posts in the menu\"", page);
            foreach (var client in new[] { admin, editor })
            {
                Assert.DoesNotContain("\"Posts\"", await client.GetStringAsync("/admin/api/me/menu"));
                Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/posts")).StatusCode);
            }

            // Hiding a group hides what is inside it, here also the link to the menu page.
            page = await SwitchAsync("Admin", false);
            Assert.Contains("Open /admin/auth/menu to show it again.", page);
            Assert.DoesNotContain("\"Users\"", await admin.GetStringAsync("/admin/api/me/menu"));

            Assert.Contains("\"Admin\" is shown in the menu.", await SwitchAsync("Admin", true));
            await SwitchAsync("Posts", true);
            Assert.Contains("\"Users\"", await admin.GetStringAsync("/admin/api/me/menu"));
            Assert.Contains("\"Posts\"", await editor.GetStringAsync("/admin/api/me/menu"));

            // The editor may not use the switch.
            Assert.StartsWith("/admin/auth/denied", (await PostAsync(editor, "Posts", false)).PathAndQuery);
            Assert.Contains("\"Posts\"", await editor.GetStringAsync("/admin/api/me/menu"));
        }
        finally
        {
            using var scope = _app.Services.CreateScope();
            var menus = scope.ServiceProvider.GetRequiredService<MenuAdminService>();
            await menus.SetActiveAsync(AccessSnapshot.System, ids["Admin"], true);
            await menus.SetActiveAsync(AccessSnapshot.System, ids["Posts"], true);
        }
    }

    [Fact]
    public async Task Api_request_without_permission_gets_403()
    {
        var client = await _app.LoginAsync("editor", "Editor#12345");
        var request = new HttpRequestMessage(HttpMethod.Get, "/admin/auth/users");
        request.Headers.Accept.ParseAdd("application/json");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Permission_changes_apply_on_the_next_request()
    {
        var client = await _app.LoginAsync("editor", "Editor#12345");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/posts")).StatusCode);

        int editorRoleId;
        int listPermissionId;
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>();
            editorRoleId = (await db.Roles.FirstAsync(r => r.Slug == "editor")).Id;
            listPermissionId = (await db.Permissions.FirstAsync(p => p.Slug == "posts.list")).Id;
            var roles = scope.ServiceProvider.GetRequiredService<RoleAdminService>();
            var role = (await roles.GetAsync(editorRoleId))!;
            await roles.UpdateAsync(AccessSnapshot.System, editorRoleId, new RoleInput
            {
                Name = role.Name, Slug = role.Slug,
                PermissionIds = role.Permissions.Select(p => p.PermissionId).Where(id => id != listPermissionId).ToList(),
            });
        }

        try
        {
            Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/admin/posts")).StatusCode);
        }
        finally
        {
            using var scope = _app.Services.CreateScope();
            var roles = scope.ServiceProvider.GetRequiredService<RoleAdminService>();
            var role = (await roles.GetAsync(editorRoleId))!;
            await roles.UpdateAsync(AccessSnapshot.System, editorRoleId, new RoleInput
            {
                Name = role.Name, Slug = role.Slug,
                PermissionIds = role.Permissions.Select(p => p.PermissionId).Append(listPermissionId).ToList(),
            });
        }
    }

    [Fact]
    public async Task HasPermission_attribute_is_enforced_on_minimal_api()
    {
        var admin = await _app.LoginAsync("admin", "Admin#12345");
        var response = await admin.PostAsync("/admin/api/posts/1/feature", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Logout_requires_post()
    {
        var client = await _app.LoginAsync("admin", "Admin#12345");
        var get = await client.GetAsync("/admin/auth/logout");
        Assert.Equal(HttpStatusCode.Redirect, get.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin")).StatusCode); // still signed in

        var token = SampleAppFactory.Token(await client.GetStringAsync("/admin"));
        var post = await client.PostAsync("/admin/auth/logout", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/admin")).StatusCode); // signed out
    }

    [Fact]
    public async Task Open_redirect_is_blocked()
    {
        var client = _app.Browser();
        var page = await client.GetStringAsync("/admin/auth/login?returnUrl=https://evil.example");
        var response = await client.PostAsync("/admin/auth/login?returnUrl=https://evil.example", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = "admin",
            ["Password"] = "Admin#12345",
            ["ReturnUrl"] = "https://evil.example",
            ["__RequestVerificationToken"] = SampleAppFactory.Token(page),
        }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.DoesNotContain("evil", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Last_super_admin_cannot_be_removed_and_escalation_is_blocked()
    {
        using var scope = _app.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<SuperAdminDbContext>();
        var users = sp.GetRequiredService<UserAdminService>();
        var roles = sp.GetRequiredService<RoleAdminService>();
        var access = sp.GetRequiredService<IAccessService>();

        var admin = await db.Users.FirstAsync(u => u.UserName == "admin");
        var ex = await Assert.ThrowsAsync<SuperAdminValidationException>(() => users.DeleteAsync(AccessSnapshot.System, admin.Id));
        Assert.Contains("last active super administrator", ex.Message);

        // The editor may not grant "*" to its own role.
        var editorUser = await db.Users.FirstAsync(u => u.UserName == "editor");
        var editor = (await access.GetSnapshotAsync(editorUser.Id))!;
        var editorRole = await db.Roles.Include(r => r.Permissions).FirstAsync(r => r.Slug == "editor");
        var wildcard = await db.Permissions.FirstAsync(p => p.Slug == "*");
        await Assert.ThrowsAsync<SuperAdminValidationException>(() => roles.UpdateAsync(editor, editorRole.Id, new RoleInput
        {
            Name = editorRole.Name, Slug = editorRole.Slug,
            PermissionIds = editorRole.Permissions.Select(p => p.PermissionId).Append(wildcard.Id).ToList(),
        }));

        // ...and may not change the super admin account.
        await Assert.ThrowsAsync<SuperAdminValidationException>(() => users.UpdateAsync(editor, admin.Id, new UserInput
        {
            UserName = "admin", DisplayName = "x", Password = "Hijacked#12345", IsActive = true,
        }));
    }

    [Fact]
    public async Task Lockout_after_repeated_failures()
    {
        using (var scope = _app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<UserAdminService>().CreateAsync(AccessSnapshot.System, new UserInput
            {
                UserName = "locky", DisplayName = "Locky", Password = "Locky#12345",
            });
        }

        var client = _app.Browser();
        for (var i = 0; i < 5; i++)
        {
            await SampleAppFactory.PostLoginAsync(client, "locky", "bad");
        }

        var response = await SampleAppFactory.PostLoginAsync(client, "locky", "Locky#12345");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("locked", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Write_requests_are_recorded_in_the_operation_log()
    {
        var client = await _app.LoginAsync("admin", "Admin#12345");
        var token = SampleAppFactory.Token(await client.GetStringAsync("/admin/auth/setting"));
        await client.PostAsync("/admin/auth/setting", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.DisplayName"] = "Administrator",
            ["Input.Email"] = "admin@example.com",
            ["__RequestVerificationToken"] = token,
        }));

        for (var i = 0; i < 50; i++)
        {
            using var scope = _app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>();
            var entry = await db.OperationLogs.OrderByDescending(l => l.Id).FirstOrDefaultAsync(l => l.Path == "/admin/auth/setting");
            if (entry is not null)
            {
                Assert.Equal("POST", entry.Method);
                Assert.DoesNotContain("RequestVerificationToken", entry.Input);
                return;
            }

            await Task.Delay(100);
        }

        Assert.Fail("No operation log entry was written.");
    }
}

/// <summary>A <see cref="SampleAppFactory"/> with its own database, settings and service overrides.</summary>
public sealed class ConfiguredAppFactory : SampleAppFactory
{
    public ConfiguredAppFactory(IReadOnlyDictionary<string, string?> settings, Action<IServiceCollection>? services = null)
        : base(settings, services)
    {
    }
}
