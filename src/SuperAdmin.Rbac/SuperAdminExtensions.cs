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
                .ValidateOnStart();

            // Data
            services.AddDbContext<SuperAdminDbContext>((sp, db) =>
            {
                configureDatabase(sp, db);
                db.ReplaceService<IModelCacheKeyFactory, SuperAdminModelCacheKeyFactory>();
            });

            // Core services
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
            services.TryAddScoped<UserAdminService>();
            services.TryAddScoped<RoleAdminService>();
            services.TryAddScoped<PermissionAdminService>();
            services.TryAddScoped<MenuAdminService>();
            services.TryAddScoped<SuperAdminQueries>();
            services.TryAddSingleton<RouteDiscoveryService>();
            services.TryAddSingleton<OperationLogQueue>();
            services.AddHostedService<OperationLogWriter>();

            // Authentication: own cookie scheme, does not change the host's default scheme.
            services.AddAuthentication().AddCookie(SuperAdminDefaults.Scheme);
            services.AddOptions<CookieAuthenticationOptions>(SuperAdminDefaults.Scheme)
                .Configure<IOptions<SuperAdminOptions>, SuperAdminRequestClassifier>((cookie, sa, classifier) =>
                {
                    var o = sa.Value;
                    var paths = classifier.Paths;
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

            // Authorization: [HasPermission], [AllowRoles], [DenyRoles].
            services.AddAuthorization();
            services.TryAddEnumerable(ServiceDescriptor.Scoped<IAuthorizationHandler, SuperAdminAuthorizationHandler>());

            // Admin panel UI (Razor Pages area "SuperAdmin" served under the route prefix).
            var mvc = services.AddRazorPages();
            AddApplicationPart(mvc.PartManager, typeof(SuperAdminOptions).Assembly);
            services.AddOptions<RazorPagesOptions>()
                .Configure<IOptions<SuperAdminOptions>>((razor, sa) => ApplyRouteConvention(razor, sa.Value));

            return services;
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

        /// <summary>Maps <c>/Areas/SuperAdmin/Pages/Auth/Users/Index</c> to <c>/{prefix}/auth/users</c>.</summary>
        private static void ApplyRouteConvention(RazorPagesOptions razor, SuperAdminOptions options)
        {
            var prefix = options.RoutePrefix?.Trim().Trim('/') ?? "";
            var area = SuperAdminDefaults.Area;
            razor.Conventions.AddAreaFolderRouteModelConvention(area, "/", model =>
            {
                foreach (var selector in model.Selectors)
                {
                    var route = selector.AttributeRouteModel;
                    if (route?.Template is not { } template
                        || !template.StartsWith(area, StringComparison.OrdinalIgnoreCase)
                        || (template.Length > area.Length && template[area.Length] != '/'))
                    {
                        continue;
                    }

                    var rest = string.Join('/', template[area.Length..]
                        .Split('/', StringSplitOptions.RemoveEmptyEntries)
                        .Select(s => s.Contains('{') ? s : s.ToLowerInvariant()));
                    route.Template = prefix.Length == 0 ? rest : rest.Length == 0 ? prefix : prefix + "/" + rest;
                }
            });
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

        /// <summary>Creates or migrates the plugin tables and seeds the default admin user, role, permissions and menu.</summary>
        public static Task InitializeSuperAdminAsync(this IHost host, CancellationToken ct = default) =>
            SuperAdminInitializer.InitializeAsync(host.Services, ct);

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
