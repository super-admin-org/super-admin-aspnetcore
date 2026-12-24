using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SuperAdmin.Rbac.Blazor;

namespace SuperAdmin.Rbac.Tests;

/// <summary>UI:Stylesheets and UI:ColorMode on the Razor Pages layout and sign-in page, and the bundled theme files.</summary>
public sealed class ThemeTests
{
    [Fact]
    public async Task Default_is_light_with_no_extra_stylesheets_or_script()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        var html = await app.Browser().GetStringAsync("/admin/auth/login");
        Assert.Contains("<html lang=\"en\" data-sa-template=\"bootstrap-classic\" data-bs-theme=\"light\">", html);
        Assert.Contains("href=\"/_content/SuperAdmin.Rbac/super-admin/css/styles.css\"", html);
        Assert.DoesNotContain("color-mode.js", html);
    }

    [Fact]
    public async Task Extra_stylesheets_and_dark_mode_reach_the_login_page_and_the_built_in_pages()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>
        {
            ["SuperAdmin:UI:Stylesheets:0"] = "~/css/brand.css",
            ["SuperAdmin:UI:Stylesheets:1"] = "https://cdn.example.com/brand.css",
            ["SuperAdmin:UI:Stylesheets:2"] = " ",
            ["SuperAdmin:UI:ColorMode"] = "Dark",
        });

        var login = await app.Browser().GetStringAsync("/admin/auth/login");
        var client = await app.LoginAsync("admin", "Admin#12345");
        var users = await client.GetStringAsync("/admin/auth/users");
        foreach (var html in new[] { login, users })
        {
            Assert.Contains("data-bs-theme=\"dark\"", html);
            Assert.Contains("<link rel=\"stylesheet\" href=\"/css/brand.css\" />", html);
            Assert.Contains("<link rel=\"stylesheet\" href=\"https://cdn.example.com/brand.css\" />", html);

            // Package CSS first, then the app's stylesheets, so the app wins.
            Assert.True(html.IndexOf("superadmin.css", StringComparison.Ordinal) < html.IndexOf("/css/brand.css", StringComparison.Ordinal));
            Assert.Equal(4, html.Split("rel=\"stylesheet\"").Length - 1);
        }
    }

    [Fact]
    public async Task Auto_mode_leaves_the_theme_to_the_head_script()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?> { ["SuperAdmin:UI:ColorMode"] = "Auto" });
        var html = await app.Browser().GetStringAsync("/admin/auth/login");
        Assert.Contains("<html lang=\"en\" data-sa-template=\"bootstrap-classic\">", html);
        Assert.Contains("<script src=\"/_content/SuperAdmin.Rbac/color-mode.js\" data-color-mode=\"auto\"></script>", html);
        Assert.True(html.IndexOf("color-mode.js", StringComparison.Ordinal) < html.IndexOf("</head>", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Bundled_theme_is_Bootstrap_5_3_with_colour_variables_and_dark_mode()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        var client = app.Browser();
        var css = await client.GetStringAsync("/" + SuperAdminAssets.ThemeStylesheet);
        Assert.Contains("Bootstrap  v5.3", css);
        Assert.Contains(".text-bg-info{", css);
        Assert.Contains("--sa-accent:", css);
        Assert.Contains("--sa-sidebar-bg:", css);
        Assert.Contains("[data-bs-theme=dark]{--sa-sidebar-bg", css);
        Assert.Contains(".bg-semi-dark{background:var(--sa-sidebar-bg)}", css);

        var js = await client.GetStringAsync("/" + SuperAdminAssets.BootstrapScript);
        Assert.Contains("Bootstrap v5.3", js);
        foreach (var path in new[] { SuperAdminAssets.PanelStylesheet, SuperAdminAssets.PanelScript, SuperAdminAssets.ColorModeScript })
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/" + path)).StatusCode);
        }
    }
}

/// <summary>The Blazor shell: SuperAdminHead, SuperAdminScripts, SuperAdminLayout and the sidebar markup of SuperAdminMenu.</summary>
public sealed class BlazorShellTests
{
    private sealed class TestAntiforgery : AntiforgeryStateProvider
    {
        public override AntiforgeryRequestToken? GetAntiforgeryToken() => new("test-token", "__RequestVerificationToken");
    }

    private sealed class Shell : IAsyncDisposable
    {
        private readonly TestServices _services;
        private readonly IServiceScope _scope;
        private readonly HtmlRenderer _renderer;

        private Shell(TestServices services)
        {
            _services = services;
            _scope = services.Provider.CreateScope();
            _renderer = new HtmlRenderer(_scope.ServiceProvider, services.Provider.GetRequiredService<ILoggerFactory>());
        }

        public static async Task<Shell> CreateAsync(string uri, Action<SuperAdminOptions>? configure = null, bool signIn = true, string baseUri = "http://localhost/")
        {
            var services = new TestServices(configure, s =>
            {
                s.AddSuperAdminBlazor();
                s.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
                s.AddScoped<NavigationManager>(_ => new TestNavigationManager(uri, baseUri));
                s.AddScoped<AntiforgeryStateProvider, TestAntiforgery>();
            });
            await services.InitializeAsync();
            await services.SeedEditorAsync();
            var shell = new Shell(services);
            var user = signIn ? await services.PrincipalAsync("ed") : new ClaimsPrincipal(new ClaimsIdentity());
            ((IHostEnvironmentAuthenticationStateProvider)shell._scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>())
                .SetAuthenticationState(Task.FromResult(new AuthenticationState(user)));
            return shell;
        }

        public Task<string> Dispatch(Func<string> read) => _renderer.Dispatcher.InvokeAsync(read);

        public TestNavigationManager Navigation => (TestNavigationManager)_scope.ServiceProvider.GetRequiredService<NavigationManager>();

        public Task<string> RenderAsync<T>(Dictionary<string, object?>? parameters = null) where T : IComponent =>
            _renderer.Dispatcher.InvokeAsync(async () =>
                (await _renderer.RenderComponentAsync<T>(ParameterView.FromDictionary(parameters ?? new()))).ToHtmlString());

        public Task<HtmlRootComponent> RenderRootAsync<T>() where T : IComponent =>
            _renderer.Dispatcher.InvokeAsync(() => _renderer.RenderComponentAsync<T>());

        /// <summary>Navigates, lets the component re-render, and returns its new markup.</summary>
        public async Task<string> NavigateAsync(HtmlRootComponent root, string uri)
        {
            await _renderer.Dispatcher.InvokeAsync(() => Navigation.Go(uri));
            await root.QuiescenceTask;
            return await _renderer.Dispatcher.InvokeAsync(root.ToHtmlString);
        }

        public async ValueTask DisposeAsync()
        {
            await _renderer.DisposeAsync();
            _scope.Dispose();
            await _services.DisposeAsync();
        }
    }

    [Fact]
    public async Task Head_renders_package_css_app_stylesheets_and_colour_mode_script()
    {
        await using (var light = await Shell.CreateAsync("http://localhost/admin/posts"))
        {
            var html = await light.RenderAsync<SuperAdminHead>();
            Assert.Contains("<link rel=\"stylesheet\" href=\"_content/SuperAdmin.Rbac/super-admin/css/styles.css\" />", html);
            Assert.Contains("<link rel=\"stylesheet\" href=\"_content/SuperAdmin.Rbac/superadmin.css\" />", html);
            Assert.DoesNotContain("<script", html);
        }

        await using var auto = await Shell.CreateAsync("http://localhost/admin/posts", o =>
        {
            o.UI.Stylesheets.AddRange(new[] { "~/css/brand.css", "/root.css", "https://cdn.example.com/x.css", "" });
            o.UI.ColorMode = SuperAdminColorMode.Auto;
        });
        var head = await auto.RenderAsync<SuperAdminHead>();
        Assert.Contains("href=\"css/brand.css\"", head);
        Assert.Contains("href=\"/root.css\"", head);
        Assert.Contains("href=\"https://cdn.example.com/x.css\"", head);
        Assert.Equal(5, head.Split("rel=\"stylesheet\"").Length - 1);
        Assert.Contains("<script src=\"_content/SuperAdmin.Rbac/color-mode.js\" data-color-mode=\"auto\"></script>", head);

        var scripts = await auto.RenderAsync<SuperAdminScripts>();
        Assert.True(scripts.IndexOf("bootstrap.bundle.min.js", StringComparison.Ordinal) < scripts.IndexOf("superadmin.js", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_template_reaches_the_head_the_scripts_and_the_layout()
    {
        await using var shell = await Shell.CreateAsync("http://localhost/admin/posts", o =>
        {
            o.UI.Template = "sea";
            o.UI.Templates.Add(new SuperAdminTemplate { Name = "sea", Extends = "tailwind-light", Stylesheets = { "~/css/sea.css" }, Scripts = { "~/js/sea.js" } });
            o.UI.Stylesheets.Add("~/css/brand.css");
        });
        var head = await shell.RenderAsync<SuperAdminHead>();
        var order = new[] { "superadmin.css", "templates/tailwind-light.css", "css/sea.css", "css/brand.css" }.Select(s => head.IndexOf(s, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);

        var scripts = await shell.RenderAsync<SuperAdminScripts>();
        Assert.True(scripts.IndexOf("superadmin.js", StringComparison.Ordinal) < scripts.IndexOf("<script src=\"js/sea.js\"></script>", StringComparison.Ordinal));

        var layout = await shell.RenderAsync<SuperAdminLayout>(new() { ["Body"] = (RenderFragment)(b => b.AddContent(0, "x")) });
        Assert.Contains("<div class=\"wrapper\" data-sa-template=\"tailwind-light sea\">", layout);
    }

    [Fact]
    public async Task Menu_renders_the_sidebar_markup_and_follows_navigation()
    {
        await using var shell = await Shell.CreateAsync("http://localhost/admin/posts/5?tab=1");
        var html = await shell.RenderAsync<SuperAdminMenu>();
        Assert.Contains("<ul class=\"list-unstyled ps-0 root \" id=\"menu\">", html);
        Assert.Contains("class=\"treeview\"", html);
        Assert.Contains("data-bs-toggle=\"collapse\"", html);
        Assert.Contains("aria-expanded=\"true\"", html);
        Assert.Contains("collapse fw-normal pb-1 show", html);
        Assert.Contains("<li class=\"active\" data-sa-menu-item><a href=\"/admin/posts\"", html);
        Assert.DoesNotContain("href=\"#\"", html);
        Assert.DoesNotContain("class=\"sa-menu", html);

        // In-circuit navigation moves the active item (no new render of the layout).
        var root = await shell.RenderRootAsync<SuperAdminMenu>();
        Assert.Contains("<li class=\"active\" data-sa-menu-item>", await shell.Dispatch(root.ToHtmlString));
        var away = await shell.NavigateAsync(root, "http://localhost/elsewhere");
        Assert.DoesNotContain("class=\"active\"", away);
        Assert.Contains("<li class=\"active\" data-sa-menu-item>", await shell.NavigateAsync(root, "http://localhost/admin/posts"));

        var plain = await shell.RenderAsync<SuperAdminMenu>(new() { ["Variant"] = SuperAdminMenuVariant.Plain });
        Assert.Contains("<ul class=\"sa-menu \">", plain);
        Assert.DoesNotContain("id=\"menu\"", plain);
    }

    [Fact]
    public async Task Layout_renders_header_user_menu_sidebar_and_body()
    {
        await using var shell = await Shell.CreateAsync("http://localhost/admin/posts", o => o.Logo = "<b>Acme</b> Admin");
        RenderFragment body = b => b.AddMarkupContent(0, "<p id=\"page-body\">Hello</p>");
        var html = await shell.RenderAsync<SuperAdminLayout>(new() { ["Body"] = body });

        Assert.Contains("custom-navbar", html);
        Assert.Contains("<span class=\"long\"><b>Acme</b> Admin</span>", html);
        Assert.Contains("id=\"menu-toggle\"", html);
        Assert.Contains("id=\"sa-menu-search\"", html);
        Assert.Contains("<span class=\"hidden-xs\">Ed</span>", html);
        Assert.Contains("<form method=\"post\" action=\"/admin/auth/logout\" class=\"m-0\">", html);
        Assert.Contains("name=\"__RequestVerificationToken\" value=\"test-token\"", html);
        Assert.Contains("href=\"/admin/auth/setting\"", html);
        Assert.Contains("_content/SuperAdmin.Rbac/super-admin/gfx/user.svg", html);
        Assert.Contains("id=\"menu\"", html);
        Assert.Contains("<main id=\"main\" class=\"p-4\"><p id=\"page-body\">Hello</p>", html);
    }

    [Fact]
    public async Task Layout_shows_the_manual_of_the_current_page()
    {
        await using var shell = await Shell.CreateAsync("http://localhost/base/admin/posts", o =>
        {
            o.Manual.ShowProject = true;
            o.Manuals["posts"] = new PageManual
            {
                English = "Every post.",
                Steps = { new ManualStep("#title", "Type <b>it</b>.") },
                Needs = { new ManualNeed("dashboard", "Look first."), new ManualNeed("posts", "Open the list.") },
            };
        }, baseUri: "http://localhost/base/");
        var html = await shell.RenderAsync<SuperAdminLayout>(new() { ["Body"] = (RenderFragment)(b => b.AddContent(0, "x")) });
        Assert.Contains("data-manual-page=\"posts\"", html);
        Assert.Contains("Every post.", html);
        Assert.Contains("data-manual-step=\"#title\"", html);
        Assert.Contains("Type &lt;b&gt;it&lt;/b&gt;.", html);
        Assert.Contains("<strong>Dashboard:</strong>", html); // the editor may not open the dashboard here
        Assert.Contains("<a href=\"/base/admin/posts\">posts</a>", html);
        Assert.Contains("data-manual-open", html);

        var root = await shell.RenderRootAsync<SuperAdminPageManual>();
        Assert.DoesNotContain("data-manual-box", await shell.NavigateAsync(root, "http://localhost/base/elsewhere"));
    }

    [Fact]
    public async Task Links_are_root_relative_and_keep_the_path_base()
    {
        await using var shell = await Shell.CreateAsync("http://localhost/base/admin/posts", baseUri: "http://localhost/base/");
        var html = await shell.RenderAsync<SuperAdminLayout>(new() { ["Body"] = (RenderFragment)(b => b.AddContent(0, "x")) });

        Assert.Contains("<li class=\"active\" data-sa-menu-item><a href=\"/base/admin/posts\"", html);
        Assert.Contains("action=\"/base/admin/auth/logout\"", html);
        Assert.Contains("href=\"/base/admin/auth/setting\"", html);
        Assert.Contains("href=\"/base/admin\"", html);
        Assert.DoesNotContain("http://localhost", html);
    }

    [Fact]
    public async Task Layout_without_a_user_has_no_user_menu_or_menu_items()
    {
        await using var shell = await Shell.CreateAsync("http://localhost/admin/posts", signIn: false);
        var html = await shell.RenderAsync<SuperAdminLayout>(new() { ["Body"] = (RenderFragment)(b => b.AddContent(0, "x")) });
        Assert.DoesNotContain("sa-user-menu", html);
        Assert.DoesNotContain("id=\"menu\"", html);
        Assert.Contains("custom-navbar", html);
    }
}
