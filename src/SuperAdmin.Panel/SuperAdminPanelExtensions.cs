using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using SuperAdmin.Panel;
using SuperAdmin.Panel.Internal;
using SuperAdmin.Rbac;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.History;

namespace SuperAdmin.Panel
{
    /// <summary>The resources of the panel, and what their pages share.</summary>
    public sealed partial class SuperAdminPanelOptions
    {
        internal List<(Type Type, string Slug, string Title)> Resources { get; } = new();

        /// <summary>
        /// Where the files of image and file columns are, when the database holds only a part of their URL such as <c>covers/1.png</c>.
        /// Default <c>/uploads</c>.
        /// </summary>
        public string FilesUrl { get; set; } = "/uploads";

        /// <summary>
        /// Where <see cref="LocalPanelFileStore"/> writes the files of file and image inputs. Default <c>wwwroot/uploads</c>, which
        /// <c>app.UseStaticFiles()</c> serves at <see cref="FilesUrl"/>.
        /// </summary>
        public string? FilesFolder { get; set; }

        /// <summary>
        /// Where files wait that a change removed from a row, so the change history can bring them back. Default
        /// <c>App_Data/super-admin-trash</c> in the folder of the application. Choose a folder that the website does not serve.
        /// </summary>
        public string? TrashFolder { get; set; }

        internal List<PanelPageEntry> Pages { get; } = new();

        internal Func<PanelContext, Task<PanelWidget?>>? DashboardContent { get; private set; }

        internal List<Func<PanelContext, Task<PanelNavbar>>> NavbarContent { get; } = new();

        /// <summary>Adds the pages of an entity.</summary>
        /// <param name="slug">Its path in the panel. <c>posts</c> gives <c>/admin/posts</c>; <c>shop/orders</c> works too.</param>
        /// <param name="title">Its name for the admin. The default is made from the slug.</param>
        public SuperAdminPanelOptions Resource<TResource>(string slug, string? title = null)
            where TResource : PanelResource
        {
            Resources.Add((typeof(TResource), Slug(slug), title ?? Title(slug)));
            return this;
        }

        /// <summary>
        /// Adds a page of widgets, such as a report:
        /// <code>panel.Page("reports", "Reports", async context => new Row { new InfoBox { Title = "Orders", Value = await ... } });</code>
        /// </summary>
        /// <param name="slug">Its path in the panel, as for a resource.</param>
        /// <param name="title">Its name for the admin. The default is made from the slug.</param>
        /// <param name="content">The content of the page, for each request.</param>
        public SuperAdminPanelOptions Page(string slug, string? title, Func<PanelContext, Task<PanelWidget?>> content)
        {
            ArgumentNullException.ThrowIfNull(content);
            Pages.Add(new PanelPageEntry(Slug(slug), title ?? Title(slug), PanelPageKind.Widgets, info => new WidgetPage(info, content)));
            return this;
        }

        /// <summary>Adds a page with a form that saves no row, such as a message to send. See <see cref="FormPage{T}"/>.</summary>
        public SuperAdminPanelOptions FormPage<T>(string slug, string? title, FormPage<T> page)
            where T : class, new()
        {
            ArgumentNullException.ThrowIfNull(page);
            Pages.Add(new PanelPageEntry(Slug(slug), title ?? Title(slug), PanelPageKind.Form, info => new FormPageEndpoints<T>(info, page)));
            return this;
        }

        /// <summary>Adds a form in steps. See <see cref="PanelSteps"/>.</summary>
        public SuperAdminPanelOptions Steps(string slug, string? title, Action<PanelSteps> build)
        {
            ArgumentNullException.ThrowIfNull(build);
            Pages.Add(new PanelPageEntry(Slug(slug), title ?? Title(slug), PanelPageKind.Steps, info =>
            {
                var steps = new PanelSteps();
                build(steps);
                return new StepsEndpoints(info, steps);
            }));
            return this;
        }

        /// <summary>
        /// Replaces the counts on the home page of the panel with widgets of your own. Return null to show the counts.
        /// <code>panel.Dashboard(async context => new Row { new InfoBox { Title = "Orders today", Value = 12, Icon = "icon-shopping-cart" } });</code>
        /// </summary>
        public SuperAdminPanelOptions Dashboard(Func<PanelContext, Task<PanelWidget?>> content)
        {
            DashboardContent = content ?? throw new ArgumentNullException(nameof(content));
            return this;
        }

        /// <summary>
        /// Adds content to the top bar, beside the menu button (Left) and beside the user menu (Right). Each call adds more.
        /// <code>panel.Navbar(async context => new PanelNavbar { Right = { new Html("&lt;span class=\"badge text-bg-warning\"&gt;Test&lt;/span&gt;") } });</code>
        /// </summary>
        public SuperAdminPanelOptions Navbar(Func<PanelContext, Task<PanelNavbar>> content)
        {
            NavbarContent.Add(content ?? throw new ArgumentNullException(nameof(content)));
            return this;
        }

        private string Slug(string? slug)
        {
            if (!SlugPattern().IsMatch(slug ?? ""))
            {
                throw new ArgumentException($"The slug \"{slug}\" must have lowercase letters, digits and dashes, with a / between its parts.", nameof(slug));
            }

            if (slug!.Split('/')[0] is "auth" or "api")
            {
                throw new ArgumentException($"The slug \"{slug}\" is taken by the pages of SuperAdmin.Rbac.", nameof(slug));
            }

            if (Resources.Any(r => r.Slug == slug) || Pages.Any(p => p.Slug == slug))
            {
                throw new ArgumentException($"Two pages of the panel have the slug \"{slug}\".", nameof(slug));
            }

            return slug;
        }

        private static string Title(string slug) => ValueText.Words(slug.Split('/')[^1].Replace('-', '_'));

        [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*(/[a-z0-9]+(-[a-z0-9]+)*)*$")]
        private static partial Regex SlugPattern();
    }
}

namespace Microsoft.Extensions.DependencyInjection
{
    public static class SuperAdminPanelServiceCollectionExtensions
    {
        /// <summary>
        /// Registers admin pages for your entities. Call it after <c>AddSuperAdmin(...)</c>:
        /// <code>
        /// builder.Services.AddSuperAdminPanel(panel => panel.Resource&lt;PostResource&gt;("posts", "Posts"));
        /// // ...
        /// app.MapSuperAdmin();
        /// app.MapSuperAdminPanel();
        /// </code>
        /// </summary>
        public static IServiceCollection AddSuperAdminPanel(this IServiceCollection services, Action<SuperAdminPanelOptions> configure)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(configure);
            services.Configure(configure);
            services.AddSingleton<IPostConfigureOptions<SuperAdminOptions>, ResourceManuals>();
            services.TryAddSingleton<IPanelFileStore, LocalPanelFileStore>();
            services.TryAddSingleton<IDeletedFiles, PanelTrash>();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<ISuperAdminDashboard, PanelDashboard>());
            services.TryAddEnumerable(ServiceDescriptor.Singleton<ISuperAdminNavbar, PanelNavbarContent>());
            services.TryAddEnumerable(ServiceDescriptor.Singleton<ISuperAdminCommand, MakeResourceCommand>());
            services.TryAddEnumerable(ServiceDescriptor.Singleton<ISuperAdminCommand, MakeFormCommand>());
            services.TryAddEnumerable(ServiceDescriptor.Singleton<ISuperAdminCommand, ExtensionsCommand>());
            AddApplicationPart(services.AddRazorPages().PartManager, typeof(SuperAdminPanelOptions).Assembly);
            return services;
        }

        /// <summary>
        /// Installs an extension of the panel, such as <c>new LogViewer()</c>. Call it after <c>AddSuperAdminPanel(...)</c>, then run
        /// <c>superadmin extensions --import</c> (or press Import on the page Extensions) to add its menu items and permissions.
        /// </summary>
        public static IServiceCollection AddSuperAdminExtension(this IServiceCollection services, IPanelExtension extension)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(extension);
            extension.ConfigureServices(services);
            services.Configure<SuperAdminPanelOptions>(options => options.Install(extension));
            return services;
        }

        private static void AddApplicationPart(ApplicationPartManager manager, Assembly assembly)
        {
            foreach (var part in ApplicationPartFactory.GetApplicationPartFactory(assembly).GetApplicationParts(assembly))
            {
                if (!manager.ApplicationParts.Any(p => p.GetType() == part.GetType() && p.Name == part.Name))
                {
                    manager.ApplicationParts.Add(part);
                }
            }
        }
    }
}

namespace Microsoft.AspNetCore.Builder
{
    public static class SuperAdminPanelApplicationExtensions
    {
        /// <summary>
        /// Checks the resources and maps their pages. A mistake in one, such as an option that does not fit a field, stops the
        /// application here with a message. No database connection is opened.
        /// </summary>
        public static IEndpointRouteBuilder MapSuperAdminPanel(this IEndpointRouteBuilder endpoints)
        {
            ArgumentNullException.ThrowIfNull(endpoints);
            var services = endpoints.ServiceProvider;
            var options = services.GetRequiredService<IOptions<SuperAdminPanelOptions>>().Value;
            if (services.GetService<SuperAdminRequestClassifier>() is not { } classifier)
            {
                throw new InvalidOperationException("Call builder.Services.AddSuperAdmin(...) first: SuperAdmin.Panel adds pages to its panel.");
            }

            // First the entity of each resource, so a detail page can link to the detail page of a related row.
            var site = new PanelSite();
            var infos = options.Resources.ToDictionary(r => r.Slug, r => new ResourceInfo(r.Slug, r.Title, classifier.Paths.Base.TrimEnd('/') + "/" + r.Slug) { Site = site });
            foreach (var (type, slug, _) in options.Resources)
            {
                if (PanelSite.EntityOf(type) is { } entity)
                {
                    site.ByEntity.TryAdd(entity, infos[slug]);
                }
            }

            using var scope = services.CreateScope();
            foreach (var (type, slug, title) in options.Resources)
            {
                try
                {
                    var resource = (PanelResource)ActivatorUtilities.CreateInstance(services, type);
                    resource.Map(endpoints, infos[slug], scope.ServiceProvider);
                }
                catch (Exception error) when ((error as TargetInvocationException)?.InnerException is { } inner)
                {
                    throw new InvalidOperationException($"The resource \"{slug}\" ({type.Name}): {inner.Message}", inner);
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException)
                {
                    throw new InvalidOperationException($"The resource \"{slug}\" ({type.Name}): {error.Message}", error);
                }
            }

            foreach (var page in options.Pages)
            {
                try
                {
                    page.Make(new ResourceInfo(page.Slug, page.Title, classifier.Paths.Base.TrimEnd('/') + "/" + page.Slug) { Site = site }).Map(endpoints);
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException)
                {
                    throw new InvalidOperationException($"The page \"{page.Slug}\": {error.Message}", error);
                }
            }

            ExtensionEndpoints.Map(endpoints, options, classifier.Paths.Base.TrimEnd('/'));

            return endpoints;
        }
    }
}
