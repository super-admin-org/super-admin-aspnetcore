using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.Tests;

/// <summary>The templates: UI:Template, UI:Templates, the Templates page and the "template" command.</summary>
public sealed class TemplateTests
{
    private const string TailwindCss = "/_content/SuperAdmin.Rbac/templates/tailwind-light.css";

    [Fact]
    public async Task Bootstrap_Classic_is_the_default_and_loads_no_template_stylesheet()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        var client = await app.LoginAsync("admin", "Admin#12345");
        foreach (var html in new[] { await app.Browser().GetStringAsync("/admin/auth/login"), await client.GetStringAsync("/admin/auth/users") })
        {
            Assert.Contains("data-sa-template=\"bootstrap-classic\"", html);
            Assert.DoesNotContain("templates/", html);
        }
    }

    [Fact]
    public async Task UI_Template_loads_its_stylesheet_after_the_package_and_before_the_app()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>
        {
            ["SuperAdmin:UI:Template"] = "tailwind-light",
            ["SuperAdmin:UI:Stylesheets:0"] = "~/css/brand.css",
        });
        var client = await app.LoginAsync("admin", "Admin#12345");
        foreach (var html in new[] { await app.Browser().GetStringAsync("/admin/auth/login"), await client.GetStringAsync("/admin/auth/users") })
        {
            Assert.Contains("data-sa-template=\"tailwind-light\"", html);
            Assert.Contains($"<link rel=\"stylesheet\" href=\"{TailwindCss}\" />", html);
            Assert.True(html.IndexOf("superadmin.css", StringComparison.Ordinal) < html.IndexOf(TailwindCss, StringComparison.Ordinal));
            Assert.True(html.IndexOf(TailwindCss, StringComparison.Ordinal) < html.IndexOf("/css/brand.css", StringComparison.Ordinal));
        }

        var css = await app.Browser().GetAsync(TailwindCss);
        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        Assert.Contains("--sa-accent: #3b82f6", await css.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_app_template_extends_another_and_brings_scripts()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>
        {
            ["SuperAdmin:UI:Template"] = "ocean",
            ["SuperAdmin:UI:Templates:0:Name"] = "ocean",
            ["SuperAdmin:UI:Templates:0:Label"] = "Ocean",
            ["SuperAdmin:UI:Templates:0:Extends"] = "tailwind-light",
            ["SuperAdmin:UI:Templates:0:Stylesheets:0"] = "~/css/ocean.css",
            ["SuperAdmin:UI:Templates:0:Scripts:0"] = "/js/ocean.js",
            ["SuperAdmin:UI:Templates:0:Swatches:Sidebar"] = "#0c4a6e",
        });
        var client = await app.LoginAsync("admin", "Admin#12345");
        var html = await client.GetStringAsync("/admin/auth/roles");
        Assert.Contains("data-sa-template=\"tailwind-light ocean\"", html);
        Assert.True(html.IndexOf(TailwindCss, StringComparison.Ordinal) < html.IndexOf("/css/ocean.css", StringComparison.Ordinal));
        Assert.True(html.IndexOf("superadmin.js", StringComparison.Ordinal) < html.IndexOf("<script src=\"/js/ocean.js\"></script>", StringComparison.Ordinal));

        var page = await client.GetStringAsync("/admin/auth/templates");
        Assert.Contains("--sa-tp-sidebar:#0c4a6e", page);
        Assert.Contains("ocean &#xB7; extends tailwind-light", page);
    }

    [Fact]
    public async Task The_Templates_page_activates_a_template_for_everyone_and_goes_back_to_the_default()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        var admin = await app.LoginAsync("admin", "Admin#12345");
        var editor = await app.LoginAsync("editor", "Editor#12345");

        var denied = await editor.GetAsync("/admin/auth/templates");
        Assert.StartsWith("/admin/auth/denied", denied.Headers.Location!.PathAndQuery);

        var page = await admin.GetStringAsync("/admin/auth/templates");
        Assert.Contains("Bootstrap Classic", page);
        Assert.Contains("Tailwind Light", page);
        Assert.Contains("data-manual=\"templates\"", page);
        Assert.DoesNotContain("data-manual=\"template-reset\"", page);

        var saved = await PostAsync(admin, "?handler=Activate", ("name", "tailwind-light"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Contains("The panel uses Tailwind Light now.", await admin.GetStringAsync("/admin/auth/templates"));
        Assert.Contains(TailwindCss, await editor.GetStringAsync("/admin/posts"));
        Assert.Contains(TailwindCss, await app.Browser().GetStringAsync("/admin/auth/login"));
        Assert.Contains("data-manual=\"template-reset\"", await admin.GetStringAsync("/admin/auth/templates"));

        await PostAsync(admin, "?handler=Activate", ("name", "neon"));
        Assert.Contains("There is no template &quot;neon&quot;.", await admin.GetStringAsync("/admin/auth/templates"));

        await PostAsync(admin, "?handler=Reset");
        Assert.DoesNotContain(TailwindCss, await editor.GetStringAsync("/admin/posts"));
        var settings = await app.Services.GetRequiredService<IPanelSettings>().GetAsync();
        Assert.Equal("bootstrap-classic", settings.Template);
        Assert.False(settings.HasOwnTemplate);

        static async Task<HttpResponseMessage> PostAsync(HttpClient client, string handler, params (string Key, string Value)[] fields)
        {
            var token = SampleAppFactory.Token(await client.GetStringAsync("/admin/auth/templates"));
            return await client.PostAsync("/admin/auth/templates" + handler, new FormUrlEncodedContent(
                fields.Append(("__RequestVerificationToken", token)).Select(f => KeyValuePair.Create(f.Item1, f.Item2))));
        }
    }

    [Fact]
    public async Task A_template_that_the_app_removed_falls_back_to_the_default()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        var admin = await app.LoginAsync("admin", "Admin#12345");
        var factory = app.Services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Settings.Add(new Domain.SaSetting { Key = "panel.template", Value = "gone", UpdatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        await app.Services.GetRequiredService<Caching.IRbacCache>().InvalidateAsync();
        Assert.Contains("data-sa-template=\"bootstrap-classic\"", await admin.GetStringAsync("/admin/auth/users"));
        Assert.False((await app.Services.GetRequiredService<IPanelSettings>().GetAsync()).HasOwnTemplate);
    }

    [Fact]
    public async Task The_seed_has_the_permission_and_the_menu_item()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        _ = app.Browser();
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync();
        Assert.True(await db.Permissions.AnyAsync(p => p.Slug == "auth.templates"));
        Assert.True(await db.Menus.AnyAsync(m => m.Url == "/admin/auth/templates" && m.Title == "Templates"));
    }

    public static TheoryData<Action<UiOptions>, string> Mistakes => new()
    {
        { ui => ui.Template = "neon", "UI:Template names the template \"neon\", which isn't installed" },
        { ui => ui.Templates.Add(new SuperAdminTemplate { Name = "Ocean" }), "the name \"Ocean\" must have lowercase letters" },
        { ui => ui.Templates.Add(new SuperAdminTemplate { Name = "tailwind-light" }), "two templates are named \"tailwind-light\"" },
        { ui => ui.Templates.AddRange(new[] { new SuperAdminTemplate { Name = "a" }, new SuperAdminTemplate { Name = "a" } }), "two templates are named \"a\"" },
        { ui => ui.Templates.Add(new SuperAdminTemplate { Name = "a", Extends = "b" }), "extends \"b\", which isn't a template" },
        { ui => ui.Templates.AddRange(new[] { new SuperAdminTemplate { Name = "a", Extends = "b" }, new SuperAdminTemplate { Name = "b", Extends = "a" } }), "extends itself" },
        { ui => ui.Templates.Add(new SuperAdminTemplate { Name = "a", Swatches = { Primary = "red;x:y" } }), "the colour \"red;x:y\" for Primary" },
    };

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void Mistakes_in_the_configuration_are_explained(Action<UiOptions> configure, string message)
    {
        var ui = new UiOptions();
        configure(ui);
        Assert.Contains(message, SuperAdminTemplates.Problem(ui));
    }

    [Fact]
    public async Task A_mistake_stops_the_app_at_startup()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?> { ["SuperAdmin:UI:Template"] = "neon" });
        var ex = Assert.ThrowsAny<Exception>(() => app.Browser());
        Assert.Contains("\"neon\", which isn't installed", (ex as OptionsValidationException ?? ex.InnerException as OptionsValidationException)?.Message ?? ex.ToString());
    }

    [Fact]
    public void Lineage_stylesheets_and_attribute_follow_extends()
    {
        var ui = new UiOptions();
        ui.Templates.Add(new SuperAdminTemplate { Name = "ocean", Extends = "tailwind-light", Stylesheets = { "~/ocean.css", " " } });
        ui.Templates.Add(new SuperAdminTemplate { Name = "deep", Extends = "ocean", Scripts = { "/deep.js" } });
        var templates = new SuperAdminTemplates(Options.Create(new SuperAdminOptions { UI = ui }));
        var deep = templates.Resolve("DEEP");
        Assert.Equal(new[] { "tailwind-light", "ocean", "deep" }, templates.Lineage(deep).Select(t => t.Name));
        Assert.Equal(new[] { SuperAdminTemplates.TailwindLightStylesheet, "~/ocean.css" }, templates.Stylesheets(deep));
        Assert.Equal(new[] { "/deep.js" }, templates.Scripts(deep));
        Assert.Equal("tailwind-light ocean deep", templates.Attribute(deep));
        Assert.Equal("bootstrap-classic", templates.Resolve("nothing").Name);
        Assert.Equal("deep", templates.Resolve("deep").DisplayName);
    }
}

[Collection("Console")]
public sealed class TemplateCommandTests
{
    [Fact]
    public async Task The_command_lists_picks_and_resets_the_template()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        _ = app.Browser();
        var (output, code) = await RunAsync(app.Services, "template");
        Assert.True(code == 0, output);
        Assert.Contains("* bootstrap-classic", output);
        Assert.Contains("(active, default)", output);
        Assert.Contains("  tailwind-light", output);

        (output, code) = await RunAsync(app.Services, "template", "tailwind-light");
        Assert.True(code == 0, output);
        Assert.Contains("the panel uses tailwind-light now", output);
        Assert.Equal("tailwind-light", (await app.Services.GetRequiredService<IPanelSettings>().GetAsync()).Template);

        (output, code) = await RunAsync(app.Services, "template", "neon");
        Assert.Equal(1, code);
        Assert.Contains("There is no template \"neon\"", output);

        (output, _) = await RunAsync(app.Services, "template", "--reset");
        Assert.Contains("default template, bootstrap-classic", output);
        Assert.Equal("bootstrap-classic", (await app.Services.GetRequiredService<IPanelSettings>().GetAsync()).Template);
    }

    [Fact]
    public async Task Commands_of_other_packages_run_and_show_in_the_usage()
    {
        var command = new EchoCommand();
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>(), services => services.AddSingleton<ISuperAdminCommand>(command));
        _ = app.Browser();
        var (output, code) = await RunAsync(app.Services, "echo", "hello", "--loud", "--times", "2");
        Assert.True(code == 0, output);
        Assert.Equal("hello|2|True", command.Seen);

        (output, code) = await RunAsync(app.Services, "nothing");
        Assert.Equal(2, code);
        Assert.Contains("More commands:", output);
        Assert.Contains("echo <text>", output);
        Assert.Contains("template [<name>] [--reset]", output);

        (output, code) = await RunAsync(app.Services, "echo");
        Assert.Equal(1, code);
        Assert.Contains("superadmin: Say something.", output);
    }

    private sealed class EchoCommand : ISuperAdminCommand
    {
        public string? Seen { get; private set; }

        public string Name => "echo";

        public string Usage => "echo <text> [--loud] [--times <n>]   repeat the text";

        public Task RunAsync(SuperAdminCommandContext context, CancellationToken ct)
        {
            var text = context.Positional("--loud").FirstOrDefault() ?? throw new InvalidOperationException("Say something.");
            Seen = $"{text}|{context.Option("--times")}|{context.Flag("--loud")}";
            return Task.CompletedTask;
        }
    }

    private static async Task<(string Output, int ExitCode)> RunAsync(IServiceProvider services, params string[] args)
    {
        var output = new StringWriter();
        var (originalOut, originalError, originalCode) = (Console.Out, Console.Error, Environment.ExitCode);
        Console.SetOut(output);
        Console.SetError(output);
        Environment.ExitCode = 0;
        try
        {
            Assert.True(await SuperAdminCommands.RunAsync(services, args.Prepend("superadmin").ToArray(), CancellationToken.None));
            return (output.ToString(), Environment.ExitCode);
        }
        finally
        {
            Environment.ExitCode = originalCode;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }
}
