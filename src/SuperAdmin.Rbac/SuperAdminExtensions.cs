using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac;
using SuperAdmin.Rbac.Authentication;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Caching;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Discovery;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Events;
using SuperAdmin.Rbac.Management;
using SuperAdmin.Rbac.Menu;
using SuperAdmin.Rbac.OperationLog;

namespace Microsoft.Extensions.DependencyInjection
{
    public static class SuperAdminServiceCollectionExtensions
    {
        /// <summary>
        /// Registers authentication (cookie scheme <c>SuperAdmin</c>), URL/role/permission authorization,
        /// the role-aware menu, the management services and the admin panel (Razor Pages).
        /// </summary>
        /// <param name="services">Service collection.</param>
        /// <param name="configuration">Usually <c>builder.Configuration.GetSection("SuperAdmin")</c>. May be null.</param>
        /// <param name="configureDatabase">Selects the EF Core provider, for example <c>db => db.UseSqlServer(cs)</c>.</param>
        /// <param name="configure">Optional code configuration, applied after <paramref name="configuration"/>.</param>
        public static IServiceCollection AddSuperAdmin(
            this IServiceCollection services,
            IConfiguration? configuration,
            Action<DbContextOptionsBuilder> configureDatabase,
            Action<SuperAdminOptions>? configure = null)
        {
            ArgumentNullException.ThrowIfNull(configureDatabase);
            return services.AddSuperAdmin(configuration, (_, db) => configureDatabase(db), configure);
        }

        /// <inheritdoc cref="AddSuperAdmin(IServiceCollection, IConfiguration?, Action{DbContextOptionsBuilder}, Action{SuperAdminOptions}?)"/>
        public static IServiceCollection AddSuperAdmin(
            this IServiceCollection services,
            IConfiguration? configuration,
            Action<IServiceProvider, DbContextOptionsBuilder> configureDatabase,
            Action<SuperAdminOptions>? configure = null)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(configureDatabase);

            var options = services.AddOptions<SuperAdminOptions>();
            if (configuration is not null)
            {
                options.Bind(configuration);
            }

            if (configure is not null)
            {
                options.Configure(configure);
            }

            options
                .Validate(o => !string.IsNullOrWhiteSpace(o.Auth.CookieName), "SuperAdmin:Auth:CookieName is required.")
                .Validate(o => o.Auth.PasswordMinLength >= 1 && o.Auth.PasswordMaxLength >= o.Auth.PasswordMinLength, "SuperAdmin:Auth password lengths are invalid.")
                .Validate(o => o.Auth.ExpireMinutes > 0, "SuperAdmin:Auth:ExpireMinutes must be positive.")
                .Validate(
                    o => o.Auth.TwoFactor == TwoFactorMode.Off || o.UI.EffectivePages.HasFlag(SuperAdminPages.Account),
                    "SuperAdmin:Auth:TwoFactor needs the account pages (UI:Enabled = true and UI:Pages with Account): they hold the code and setup pages.")
                .ValidateOnStart();

            // Data. A factory, not a scoped context: in a Blazor Server circuit a scoped DbContext lives as long as
            // the circuit and concurrent calls fail with "A second operation was started on this context".
            // The plugin creates one short-lived context per operation. SuperAdminDbContext can still be injected
            // as a scoped service (for example in seeding code); each scope gets its own instance.
            services.AddDbContextFactory<SuperAdminDbContext>((sp, db) =>
            {
                configureDatabase(sp, db);
                db.ReplaceService<IModelCacheKeyFactory, SuperAdminModelCacheKeyFactory>();
            });
            services.TryAddScoped(sp => sp.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContext());

            // Core services
            services.TryAddSingleton(TimeProvider.System);
            services.AddHttpContextAccessor();
            services.TryAddSingleton<SuperAdminRequestClassifier>();
            services.TryAddSingleton<RbacCache>();
            services.TryAddSingleton<IRbacCache>(sp => sp.GetRequiredService<RbacCache>());
            services.TryAddSingleton<IAccessService, AccessService>();
            services.TryAddSingleton<IMenuService, MenuService>();
            services.TryAddScoped<ICurrentAdmin, CurrentAdmin>();
            services.TryAddSingleton<IPasswordHasher<SaUser>, PasswordHasher<SaUser>>();
            services.TryAddSingleton<LoginRateLimiter>();
            services.TryAddScoped<LoginService>();
            services.TryAddScoped<TwoFactorService>();
            services.TryAddScoped<UserAdminService>();
            services.TryAddScoped<RoleAdminService>();
            services.TryAddScoped<PermissionAdminService>();
            services.TryAddScoped<MenuAdminService>();
            services.TryAddScoped<SuperAdminQueries>();
            services.TryAddSingleton<RouteDiscoveryService>();
            services.TryAddSingleton<SuperAdminEventDispatcher>();
            services.TryAddSingleton<OperationLogQueue>();
            services.TryAddEnumerable(ServiceDescriptor.Scoped<IOperationLogSink, DatabaseOperationLogSink>());
            services.AddHostedService<OperationLogWriter>();

            // Authentication: own cookie scheme. It becomes the default scheme only with Auth:SetDefaultScheme = true.
            // The second scheme holds the password step of a two-factor sign-in, and is never a sign-in by itself.
            services.AddDataProtection();
            services.AddAuthentication()
                .AddCookie(SuperAdminDefaults.Scheme)
                .AddCookie(SuperAdminDefaults.TwoFactorScheme);
            services.AddOptions<CookieAuthenticationOptions>(SuperAdminDefaults.TwoFactorScheme)
                .Configure<IOptions<SuperAdminOptions>, SuperAdminRequestClassifier, TimeProvider>((cookie, sa, classifier, time) =>
                {
                    var o = sa.Value;
                    cookie.TimeProvider = time;
                    cookie.Cookie.Name = o.Auth.CookieName + ".TwoFactor";
                    cookie.Cookie.HttpOnly = true;
                    cookie.Cookie.SameSite = SameSiteMode.Lax;
                    cookie.Cookie.SecurePolicy = o.Auth.CookieSecurePolicy;
                    cookie.Cookie.IsEssential = true;
                    cookie.LoginPath = classifier.Paths.Login;
                    cookie.ExpireTimeSpan = TimeSpan.FromMinutes(5);
                    cookie.SlidingExpiration = false;
                });
            services.AddOptions<AuthenticationOptions>()
                .Configure<IOptions<SuperAdminOptions>>((authentication, sa) =>
                {
                    if (sa.Value.Auth.SetDefaultScheme)
                    {
                        authentication.DefaultScheme = SuperAdminDefaults.Scheme;
                    }
                });
            services.AddOptions<CookieAuthenticationOptions>(SuperAdminDefaults.Scheme)
                .Configure<IOptions<SuperAdminOptions>, SuperAdminRequestClassifier, TimeProvider>((cookie, sa, classifier, time) =>
                {
                    var o = sa.Value;
                    var paths = classifier.Paths;
                    cookie.TimeProvider = time;
                    cookie.Cookie.Name = o.Auth.CookieName;
                    cookie.Cookie.HttpOnly = true;
                    cookie.Cookie.SameSite = SameSiteMode.Lax;
                    cookie.Cookie.SecurePolicy = o.Auth.CookieSecurePolicy;
                    cookie.Cookie.IsEssential = true;
                    cookie.LoginPath = paths.Login;
                    cookie.LogoutPath = paths.Logout;
                    cookie.AccessDeniedPath = paths.Denied;
                    cookie.ReturnUrlParameter = "returnUrl";
                    cookie.ExpireTimeSpan = TimeSpan.FromMinutes(o.Auth.ExpireMinutes);
                    cookie.SlidingExpiration = o.Auth.SlidingExpiration;
                    cookie.Events.OnRedirectToLogin = ctx =>
                    {
                        if (classifier.IsApi(ctx.Request))
                        {
                            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            return Task.CompletedTask;
                        }

                        ctx.Response.Redirect(ctx.RedirectUri);
                        return Task.CompletedTask;
                    };
                    cookie.Events.OnRedirectToAccessDenied = ctx =>
                    {
                        if (classifier.IsApi(ctx.Request))
                        {
                            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                            return Task.CompletedTask;
                        }

                        ctx.Response.Redirect(ctx.RedirectUri);
                        return Task.CompletedTask;
                    };
                });

            // Authorization: [HasPermission], [AllowRoles], [DenyRoles], [HasUrlPermission] / policy "sa:url".
            services.AddAuthorization(o =>
                o.AddPolicy(SuperAdminDefaults.UrlPolicy, p => p.AddRequirements(new UrlPermissionRequirement())));
            services.TryAddEnumerable(ServiceDescriptor.Scoped<IAuthorizationHandler, SuperAdminAuthorizationHandler>());

            // Admin panel UI (Razor Pages area "SuperAdmin" served under the route prefix).
            var mvc = services.AddRazorPages();
            AddApplicationPart(mvc.PartManager, typeof(SuperAdminOptions).Assembly);
            services.AddOptions<RazorPagesOptions>()
                .Configure<IOptions<SuperAdminOptions>>((razor, sa) => ApplyRouteConvention(razor, sa.Value));

            return services;
        }

        /// <summary>
        /// SQL that creates the plugin tables for the configured provider, table prefix and schema, for teams that
        /// create schemas with scripts instead of EF Core migrations (use with <c>Database:Mode = None</c>).
        /// It also adds columns of newer package versions to existing tables, so one script installs and upgrades.
        /// Safe to run again on SQL Server, PostgreSQL, MySQL and Oracle (SQLite: upgrade statements are commented out).
        /// No database connection is opened.
        /// </summary>
        public static string GenerateSuperAdminSqlScript(this IServiceProvider services)
        {
            using var db = services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContext();
            return SuperAdminInitializer.GenerateCreateScript(db);
        }

        private static void AddApplicationPart(ApplicationPartManager manager, System.Reflection.Assembly assembly)
        {
            var factory = ApplicationPartFactory.GetApplicationPartFactory(assembly);
            foreach (var part in factory.GetApplicationParts(assembly))
            {
                if (!manager.ApplicationParts.Any(p => p.GetType() == part.GetType() && p.Name == part.Name))
                {
                    manager.ApplicationParts.Add(part);
                }
            }
        }

        /// <summary>
        /// Maps <c>/Areas/SuperAdmin/Pages/Auth/Users/Index</c> to <c>/{prefix}/auth/users</c>,
        /// and removes the routes of page groups turned off with <c>UI:Enabled</c> / <c>UI:Pages</c>.
        /// </summary>
        private static void ApplyRouteConvention(RazorPagesOptions razor, SuperAdminOptions options)
        {
            var prefix = options.RoutePrefix?.Trim().Trim('/') ?? "";
            var area = SuperAdminDefaults.Area;
            var pages = options.UI.EffectivePages;
            razor.Conventions.AddAreaFolderRouteModelConvention(area, "/", model =>
            {
                if (!pages.HasFlag(PageGroup(model.ViewEnginePath)))
                {
                    model.Selectors.Clear();
                    return;
                }

                foreach (var selector in model.Selectors)
                {
                    var route = selector.AttributeRouteModel;
                    if (route?.Template is not { } template
                        || !template.StartsWith(area, StringComparison.OrdinalIgnoreCase)
                        || (template.Length > area.Length && template[area.Length] != '/'))
                    {
                        continue;
                    }

                    // "TwoFactor" becomes "two-factor".
                    var rest = string.Join('/', template[area.Length..]
                        .Split('/', StringSplitOptions.RemoveEmptyEntries)
                        .Select(s => s.Contains('{') ? s : Regex.Replace(s, "(?<=[a-z0-9])(?=[A-Z])", "-").ToLowerInvariant()));
                    route.Template = prefix.Length == 0 ? rest : rest.Length == 0 ? prefix : prefix + "/" + rest;
                }
            });
        }

        private static SuperAdminPages PageGroup(string viewEnginePath)
        {
            string[] account = { "/Auth/Login", "/Auth/TwoFactor", "/Auth/Logout", "/Auth/Denied", "/Auth/Setting/" };
            return account.Any(a => a.EndsWith('/')
                    ? viewEnginePath.StartsWith(a, StringComparison.OrdinalIgnoreCase)
                    : viewEnginePath.Equals(a, StringComparison.OrdinalIgnoreCase))
                ? SuperAdminPages.Account
                : SuperAdminPages.Management;
        }
    }
}

namespace Microsoft.AspNetCore.Builder
{
    public static class SuperAdminApplicationExtensions
    {
        /// <summary>
        /// Adds the URL guard and the operation log. Call after <c>UseRouting()</c> (implicit in minimal hosting)
        /// and <c>UseAuthentication()</c>, and before <c>UseAuthorization()</c> / endpoint mapping.
        /// </summary>
        public static IApplicationBuilder UseSuperAdmin(this IApplicationBuilder app)
        {
            app.UseMiddleware<RbacGuardMiddleware>();
            app.UseMiddleware<OperationLogMiddleware>();
            return app;
        }

        /// <summary>Maps the admin panel pages and the <c>/{prefix}/api/me</c> JSON endpoints.</summary>
        public static IEndpointRouteBuilder MapSuperAdmin(this IEndpointRouteBuilder endpoints)
        {
            endpoints.MapRazorPages();

            var paths = endpoints.ServiceProvider.GetRequiredService<SuperAdminRequestClassifier>().Paths;
            var api = endpoints.MapGroup(paths.Api).WithMetadata(new SkipUrlPermissionAttribute());

            api.MapGet("/me", async (ICurrentAdmin admin) =>
            {
                var me = await admin.GetAsync();
                return me is null
                    ? Results.Unauthorized()
                    : Results.Ok(new
                    {
                        id = me.UserId,
                        userName = me.UserName,
                        name = me.DisplayName,
                        isSuperAdmin = me.IsSuperAdmin,
                        roles = me.RoleSlugs.Order(StringComparer.Ordinal),
                        permissions = me.PermissionSlugs.Order(StringComparer.Ordinal),
                    });
            });

            api.MapGet("/me/menu", async (ICurrentAdmin admin, IMenuService menu) =>
            {
                var me = await admin.GetAsync();
                return me is null ? Results.Unauthorized() : Results.Ok(ToJson(await menu.GetVisibleTreeAsync(me)));
            });

            return endpoints;
        }

        /// <summary>
        /// Creates or migrates the plugin tables (see <c>Database:Mode</c>), fails fast when a table or column is missing,
        /// and seeds the default admin role, permissions, menu and (see <c>Seed:AdminPassword</c>) the first admin user.
        /// </summary>
        public static Task InitializeSuperAdminAsync(this IHost host, CancellationToken ct = default) =>
            SuperAdminInitializer.InitializeAsync(host.Services, ct);

        /// <summary>
        /// SQL that creates the plugin tables for the configured provider, table prefix and schema, for teams that
        /// create schemas with scripts instead of EF Core migrations (use with <c>Database:Mode = None</c>).
        /// It also adds columns of newer package versions to existing tables, so one script installs and upgrades.
        /// Safe to run again on SQL Server, PostgreSQL, MySQL and Oracle (SQLite: upgrade statements are commented out).
        /// No database connection is opened.
        /// </summary>
        public static string GenerateSuperAdminSqlScript(this IHost host) =>
            SuperAdminServiceCollectionExtensions.GenerateSuperAdminSqlScript(host.Services);

        /// <summary>
        /// Runs a <c>superadmin</c> command line command, if <paramref name="args"/> starts with one.
        /// Returns true when a command ran: the app should then exit instead of starting the web server.
        /// <code>
        /// var app = builder.Build();
        /// if (await app.RunSuperAdminCommandAsync(args)) return;
        /// </code>
        /// Commands:
        /// <list type="bullet">
        /// <item><c>superadmin seed-admin [--user admin]</c>: creates the schema and an admin user. The password is read from the
        /// <c>SUPERADMIN_ADMIN_PASSWORD</c> environment variable or prompted for. It is never logged.</item>
        /// <item><c>superadmin sql-script [--output file.sql]</c>: prints the create script (see <see cref="GenerateSuperAdminSqlScript(IHost)"/>).</item>
        /// <item><c>superadmin reset-2fa --user name</c>: turns two-factor sign-in off for a user who lost their authenticator, and signs them out.</item>
        /// </list>
        /// </summary>
        public static Task<bool> RunSuperAdminCommandAsync(this IHost host, string[] args, CancellationToken ct = default) =>
            SuperAdminCommands.RunAsync(host.Services, args, ct);

        private static IEnumerable<object> ToJson(IEnumerable<MenuNode> nodes) =>
            nodes.Select(n => new { id = n.Id, title = n.Title, icon = n.Icon, url = n.Url, target = n.Target, children = ToJson(n.Children) });
    }

    /// <summary>Minimal API helpers.</summary>
    public static class SuperAdminEndpointConventionExtensions
    {
        public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string permission)
            where TBuilder : IEndpointConventionBuilder =>
            builder.WithMetadata(new HasPermissionAttribute(permission));

        public static TBuilder AllowRoles<TBuilder>(this TBuilder builder, params string[] roles)
            where TBuilder : IEndpointConventionBuilder =>
            builder.WithMetadata(new AllowRolesAttribute(roles));

        public static TBuilder DenyRoles<TBuilder>(this TBuilder builder, params string[] roles)
            where TBuilder : IEndpointConventionBuilder =>
            builder.WithMetadata(new DenyRolesAttribute(roles));

        public static TBuilder SkipUrlPermission<TBuilder>(this TBuilder builder)
            where TBuilder : IEndpointConventionBuilder =>
            builder.WithMetadata(new SkipUrlPermissionAttribute());
    }
}
