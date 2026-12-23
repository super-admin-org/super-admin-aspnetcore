using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SuperAdmin.Panel.Internal;
using SuperAdmin.Rbac;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Panel
{
    public sealed partial class SuperAdminPanelOptions
    {
        internal List<PanelExtensionBuilder> Extensions { get; } = new();

        /// <summary>Runs the extension's <see cref="IPanelExtension.Register"/> and checks what it added.</summary>
        internal void Install(IPanelExtension extension)
        {
            var name = extension.Name;
            if (!ExtensionName().IsMatch(name ?? ""))
            {
                throw new InvalidOperationException($"The extension \"{name}\" ({extension.GetType().Name}): the name has lowercase letters, digits and dashes, such as log-viewer.");
            }

            if (Extensions.Any(e => e.Name == name))
            {
                throw new InvalidOperationException($"Two extensions are named \"{name}\".");
            }

            var builder = new PanelExtensionBuilder(this, name!);
            try
            {
                extension.Register(builder);
                Check(builder);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            {
                throw new InvalidOperationException($"The extension \"{name}\": {error.Message}", error);
            }

            Extensions.Add(builder);
        }

        private void Check(PanelExtensionBuilder e)
        {
            for (var i = 0; i < e.MenuItems.Count; i++)
            {
                var item = e.MenuItems[i];
                if (string.IsNullOrWhiteSpace(item.Title) || string.IsNullOrWhiteSpace(item.Icon))
                {
                    throw new InvalidOperationException("a menu item needs a title and an icon.");
                }

                if (item.Title.Length > 100)
                {
                    throw new InvalidOperationException($"the menu item \"{item.Title}\" is longer than 100 characters.");
                }

                if (item.Group is not null && !e.MenuItems.Take(i).Any(g => g.IsGroup && g.Title == item.Group))
                {
                    throw new InvalidOperationException($"the menu item \"{item.Title}\" is in the group \"{item.Group}\", which MenuGroup must add first.");
                }
            }

            foreach (var permission in e.Permissions)
            {
                if (string.IsNullOrWhiteSpace(permission.Name) || string.IsNullOrWhiteSpace(permission.Slug))
                {
                    throw new InvalidOperationException("a permission needs a name and a slug.");
                }

                if (permission.Rules.Count == 0)
                {
                    throw new InvalidOperationException($"the permission \"{permission.Slug}\" has no path.");
                }

                if (Extensions.SelectMany(x => x.Permissions).Concat(e.Permissions.TakeWhile(p => p != permission))
                    .Any(p => string.Equals(p.Slug, permission.Slug, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidOperationException($"another permission has the slug \"{permission.Slug}\".");
                }
            }

            foreach (var route in e.Routes)
            {
                if (route.Path.Split('/')[0] is "auth" or "api" or "extensions")
                {
                    throw new InvalidOperationException($"the path \"{route.Path}\" is taken by the pages of the panel.");
                }
            }
        }

        [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
        private static partial Regex ExtensionName();
    }
}

namespace SuperAdmin.Panel.Internal
{
    /// <summary>Maps the endpoints of the extensions, and the page Extensions.</summary>
    internal static class ExtensionEndpoints
    {
        public static void Map(IEndpointRouteBuilder endpoints, SuperAdminPanelOptions options, string panelPath)
        {
            foreach (var extension in options.Extensions)
            {
                foreach (var route in extension.Routes)
                {
                    var path = panelPath + "/" + route.Path;
                    var endpoint = route.Method == "POST"
                        ? endpoints.MapPost(path, PanelGuard.Guarded(route.Handle)).WithDisplayName(extension.Title + ": POST " + route.Path)
                        : endpoints.MapGet(path, PanelGuard.Guarded(route.Handle));
                    if (route.Method == "GET")
                    {
                        if (route.Title is not null)
                        {
                            PageForms.Page(endpoint, route.Title);
                        }
                        else
                        {
                            endpoint.WithDisplayName(extension.Title + ": GET " + route.Path);
                        }
                    }
                }

                foreach (var map in extension.RawEndpoints)
                {
                    map(endpoints, panelPath);
                }
            }

            if (options.Extensions.Count > 0)
            {
                PageForms.Page(endpoints.MapGet(panelPath + "/extensions", PanelGuard.Guarded(context => ShowAsync(context, options))), "Extensions");
                endpoints.MapPost(panelPath + "/extensions/{name}/import", PanelGuard.Guarded(context => ImportAsync(context, options)))
                    .WithDisplayName("Import an extension");
            }
        }

        private static async Task ShowAsync(PanelContext context, SuperAdminPanelOptions options)
        {
            var html = new StringBuilder("<div class=\"row g-3\" data-manual=\"extensions\">");
            var canImport = await context.CanAsync("extensions/x/import", "POST");
            foreach (var extension in options.Extensions)
            {
                var missing = await ExtensionImport.MissingAsync(context.Services, extension, context.Cancelled);
                var first = extension.MenuItems.FirstOrDefault(m => m.Path is not null);
                html.Append("<div class=\"col-12 col-md-6 col-xl-4\"><div class=\"card h-100\"><div class=\"card-body\">")
                    .Append("<h5 class=\"card-title d-flex align-items-center gap-2\">").Append(E(extension.Title))
                    .Append(missing.Count == 0
                        ? " <span class=\"badge text-bg-success\">Imported</span>"
                        : " <span class=\"badge text-bg-warning\" data-manual=\"extension-missing\">" + missing.Count + " missing</span>")
                    .Append("</h5><p class=\"text-body-secondary small mb-2\"><code>").Append(E(extension.Name)).Append("</code></p>");
                if (extension.Description is not null)
                {
                    html.Append("<p class=\"card-text\">").Append(E(extension.Description)).Append("</p>");
                }

                html.Append("<p class=\"small mb-0\">").Append(Count(extension.MenuItems.Count, "menu item")).Append(", ")
                    .Append(Count(extension.Permissions.Count, "permission")).Append(".</p>");
                if (missing.Count > 0)
                {
                    html.Append("<ul class=\"small text-body-secondary mt-2 mb-0\">");
                    foreach (var line in missing.Take(8))
                    {
                        html.Append("<li>").Append(E(line)).Append("</li>");
                    }

                    html.Append("</ul>");
                }

                html.Append("</div><div class=\"card-footer d-flex gap-2\">");
                if (first is not null)
                {
                    html.Append("<a class=\"btn btn-sm btn-outline-secondary\" href=\"").Append(E(context.Url(first.Path!))).Append("\"><i class=\"icon-external-link-alt\"></i> Open</a>");
                }

                if (canImport && missing.Count > 0)
                {
                    html.Append("<form method=\"post\" action=\"").Append(E(context.Url("extensions/" + extension.Name + "/import"))).Append("\" data-manual=\"extension-import\">")
                        .Append(context.AntiforgeryField())
                        .Append("<button type=\"submit\" class=\"btn btn-sm btn-primary\"><i class=\"icon-download\"></i> Import</button></form>");
                }

                html.Append("</div></div></div>");
            }

            html.Append("</div>");
            await PanelResponse.ShowAsync(context, "Extensions", html.ToString(),
                "What the installed extensions add. Import adds their menu items and permissions to the database.");
        }

        private static async Task ImportAsync(PanelContext context, SuperAdminPanelOptions options)
        {
            var name = context.Http.GetRouteValue("name") as string;
            if (options.Extensions.FirstOrDefault(e => e.Name == name) is not { } extension)
            {
                await PanelResponse.NotFoundAsync(context, "There is no such extension.");
                return;
            }

            var (items, permissions) = await ExtensionImport.ImportAsync(context.Services, extension, context.Cancelled);
            PanelResponse.Redirect(context, "extensions", extension.Title + ": " + ExtensionImport.Describe(items, permissions));
        }

        public static string Count(int n, string noun) => n == 1 ? "1 " + noun : n + " " + noun + "s";

        private static string E(string? text) => ValueText.Encode(text);
    }

    /// <summary>Adds the menu items and permissions of an extension that the database lacks. It never changes a row that exists.</summary>
    internal static class ExtensionImport
    {
        /// <summary>What the database lacks, as lines for the admin.</summary>
        public static async Task<List<string>> MissingAsync(IServiceProvider services, PanelExtensionBuilder extension, CancellationToken ct)
        {
            var (menus, permissions, panelPath) = await LoadAsync(services, ct);
            var lines = new List<string>();
            foreach (var item in extension.MenuItems.Where(i => Find(menus, i, panelPath) is null))
            {
                lines.Add("Menu item " + item.Title);
            }

            foreach (var permission in extension.Permissions.Where(p => !permissions.Any(s => string.Equals(s.Slug, p.Slug, StringComparison.OrdinalIgnoreCase))))
            {
                lines.Add("Permission " + permission.Slug);
            }

            return lines;
        }

        public static async Task<(int Items, int Permissions)> ImportAsync(IServiceProvider services, PanelExtensionBuilder extension, CancellationToken ct)
        {
            var (menus, stored, panelPath) = await LoadAsync(services, ct);
            await using var scope = services.CreateAsyncScope();
            var menuAdmin = scope.ServiceProvider.GetRequiredService<MenuAdminService>();
            var permissionAdmin = scope.ServiceProvider.GetRequiredService<PermissionAdminService>();
            var items = 0;
            var permissions = 0;

            foreach (var permission in extension.Permissions)
            {
                if (stored.Any(s => string.Equals(s.Slug, permission.Slug, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                // Names are unique too, and an admin may use this one already.
                var name = stored.Any(s => string.Equals(s.Name, permission.Name, StringComparison.OrdinalIgnoreCase)) ? permission.Slug : permission.Name;
                var created = await permissionAdmin.CreateAsync(AccessSnapshot.System, new PermissionInput
                {
                    Name = name,
                    Slug = permission.Slug,
                    GroupName = extension.Title,
                    Description = "Added by the extension " + extension.Name + ".",
                    Routes = permission.Rules.Select(r => new RouteInput { Methods = r.Methods, Pattern = panelPath + "/" + r.Path }).ToList(),
                }, ct);
                stored.Add(created);
                permissions++;
            }

            var order = menus.Count == 0 ? 0 : menus.Max(m => m.SortOrder);
            foreach (var item in extension.MenuItems)
            {
                if (Find(menus, item, panelPath) is not null)
                {
                    continue;
                }

                int? parentId = item.Group is null ? null : menus.FirstOrDefault(m => m.ParentId is null && m.Url is null && m.Title == item.Group)?.Id;
                var created = await menuAdmin.CreateAsync(AccessSnapshot.System, new MenuInput
                {
                    Title = item.Title,
                    Icon = item.Icon,
                    Url = item.Path is null ? null : panelPath + "/" + item.Path,
                    ParentId = parentId,
                    SortOrder = ++order,
                }, ct);
                menus.Add(created);
                items++;
            }

            return (items, permissions);
        }

        public static string Describe(int items, int permissions) =>
            items + permissions == 0
                ? "the menu items and permissions exist already."
                : $"added {ExtensionEndpoints.Count(items, "menu item")} and {ExtensionEndpoints.Count(permissions, "permission")}.";

        private static SaMenuLike? Find(List<SaMenuLike> menus, ExtensionMenuItem item, string panelPath) =>
            item.IsGroup
                ? menus.FirstOrDefault(m => m.ParentId is null && m.Url is null && string.Equals(m.Title, item.Title, StringComparison.OrdinalIgnoreCase))
                : menus.FirstOrDefault(m => m.Url is not null && string.Equals(m.Url.TrimEnd('/'), panelPath + "/" + item.Path, StringComparison.OrdinalIgnoreCase));

        private static async Task<(List<SaMenuLike> Menus, List<SaPermissionLike> Permissions, string PanelPath)> LoadAsync(IServiceProvider services, CancellationToken ct)
        {
            var panelPath = services.GetRequiredService<SuperAdminRequestClassifier>().Paths.Base.TrimEnd('/');
            await using var db = await services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync(ct);
            var menus = await db.Menus.AsNoTracking().Select(m => new SaMenuLike(m.Id, m.ParentId, m.Title, m.Url, m.SortOrder)).ToListAsync(ct);
            var permissions = await db.Permissions.AsNoTracking().Select(p => new SaPermissionLike(p.Name, p.Slug)).ToListAsync(ct);
            return (menus, permissions, panelPath);
        }

        private sealed record SaMenuLike(int Id, int? ParentId, string Title, string? Url, int SortOrder)
        {
            public static implicit operator SaMenuLike(Rbac.Domain.SaMenu m) => new(m.Id, m.ParentId, m.Title, m.Url, m.SortOrder);
        }

        private sealed record SaPermissionLike(string Name, string Slug)
        {
            public static implicit operator SaPermissionLike(Rbac.Domain.SaPermission p) => new(p.Name, p.Slug);
        }
    }

    /// <summary><c>superadmin extensions [--import]</c>: lists the extensions, or adds their menu items and permissions.</summary>
    internal sealed class ExtensionsCommand(IOptions<SuperAdminPanelOptions> options) : ISuperAdminCommand
    {
        public string Name => "extensions";

        public string Usage => """
            extensions [--import]           list the extensions, or add their menu items and permissions
            """;

        public async Task RunAsync(SuperAdminCommandContext context, CancellationToken ct)
        {
            var extensions = options.Value.Extensions;
            if (extensions.Count == 0)
            {
                await context.Out.WriteLineAsync("superadmin: no extensions are installed. Add one with builder.Services.AddSuperAdminExtension(...).");
                return;
            }

            await context.Services.InitializeSuperAdminAsync(ct);
            var import = context.Flag("--import");
            foreach (var extension in extensions)
            {
                if (import)
                {
                    var (items, permissions) = await ExtensionImport.ImportAsync(context.Services, extension, ct);
                    await context.Out.WriteLineAsync($"superadmin: {extension.Name}: {ExtensionImport.Describe(items, permissions)}");
                    continue;
                }

                var missing = await ExtensionImport.MissingAsync(context.Services, extension, ct);
                await context.Out.WriteLineAsync($"{extension.Name,-16} {extension.Title}{(missing.Count == 0 ? "" : $" ({missing.Count} missing: run superadmin extensions --import)")}");
            }
        }
    }
}
