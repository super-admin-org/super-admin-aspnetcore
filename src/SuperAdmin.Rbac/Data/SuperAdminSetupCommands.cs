using System.Text;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Discovery;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.Data;

/// <summary>Commands that create users and fill in the menu and the permissions.</summary>
internal static partial class SuperAdminCommands
{
    private static async Task CreateUserAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        var userName = Option(args, "--user") ?? throw new InvalidOperationException("Name the user: superadmin create-user --user <name>");
        await SuperAdminInitializer.InitializeAsync(services, ct);

        var parent = Option(args, "--parent") is { } parentName ? await UserIdAsync(services, parentName, ct) : (int?)null;
        await using var scope = services.CreateAsyncScope();
        var roles = await scope.ServiceProvider.GetRequiredService<RoleAdminService>().AllAsync(ct);
        var roleIds = new List<int>();
        foreach (var slug in (Option(args, "--roles") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var role = roles.FirstOrDefault(r => r.Slug.Equals(slug, StringComparison.OrdinalIgnoreCase))
                       ?? throw new InvalidOperationException($"No role '{slug}'. The roles are: {string.Join(", ", roles.Select(r => r.Slug))}.");
            roleIds.Add(role.Id);
        }

        var user = await scope.ServiceProvider.GetRequiredService<UserAdminService>().CreateAsync(
            AccessSnapshot.System,
            new UserInput
            {
                UserName = userName,
                DisplayName = Option(args, "--name") ?? userName,
                Email = Option(args, "--email"),
                Password = NewPassword(userName),
                MustChangePassword = Flag(args, "--must-change"),
                RoleIds = roleIds,
                ParentId = parent,
            },
            ct);
        Out.WriteLine($"superadmin: created user '{user.UserName}'."
                          + (roleIds.Count == 0 ? " They have no role yet, so they can open nothing but their own settings." : ""));
    }

    private static async Task ResetPasswordAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        var userName = Option(args, "--user") ?? throw new InvalidOperationException("Name the user: superadmin reset-password --user <name>");
        await SuperAdminInitializer.InitializeAsync(services, ct);
        var id = await UserIdAsync(services, userName, ct);

        await using var scope = services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserAdminService>();
        var user = (await users.GetAsync(id, ct))!;
        await users.UpdateAsync(
            AccessSnapshot.System,
            id,
            new UserInput
            {
                UserName = user.UserName,
                DisplayName = user.DisplayName,
                Email = user.Email,
                AvatarUrl = user.AvatarUrl,
                IsActive = user.IsActive,
                Password = NewPassword(user.UserName),
                MustChangePassword = Flag(args, "--must-change"),
                RoleIds = user.Roles.Select(r => r.RoleId).ToList(),
                PermissionIds = user.Permissions.Select(p => p.PermissionId).ToList(),
            },
            ct);
        await users.UnlockAsync(AccessSnapshot.System, id, ct);
        Out.WriteLine($"superadmin: '{user.UserName}' has a new password, and their sessions are signed out."
                          + (user.IsActive ? "" : " The account is inactive: they still cannot sign in."));
    }

    /// <summary>Adds the panel's own pages, then the pages of the application, that no menu item links to.</summary>
    private static async Task MenuAsync(IServiceProvider services, string[] args, IEnumerable<EndpointDataSource>? endpoints, CancellationToken ct)
    {
        var dryRun = Flag(args, "--dry-run");
        await SuperAdminInitializer.InitializeAsync(services, ct);

        var options = services.GetRequiredService<IOptions<SuperAdminOptions>>().Value;
        var paths = new SuperAdminPaths(options);
        var discovery = services.GetRequiredService<RouteDiscoveryService>();
        var pages = (await discovery.ListAsync(AppEndpoints(endpoints), onlyProtected: true, ct))
            .Where(e => e.IsPage && !e.AllowAnonymous && !IsUnder(e.Pattern, paths.Base + "/auth") && !IsUnder(e.Pattern, paths.Api))
            .Select(e => PathNormalizer.Normalize(e.Pattern))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        await using var db = await services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync(ct);
        var menus = await db.Menus.AsNoTracking().ToListAsync(ct);
        var linked = menus.Where(m => m.Url is not null).Select(m => m.Url!.TrimEnd('/')).ToHashSet(StringComparer.OrdinalIgnoreCase);

        await using var scope = services.CreateAsyncScope();
        var admin = scope.ServiceProvider.GetRequiredService<MenuAdminService>();
        var added = 0;
        var adminRoles = await db.Roles.Where(r => r.Slug == SuperAdminDefaults.AdministratorRoleSlug).Select(r => r.Id).ToListAsync(ct);

        var panelPages = options.UI.EffectivePages.HasFlag(SuperAdminPages.Management)
            ? SuperAdminInitializer.PanelPages(paths)
            : Array.Empty<(string Title, string Icon, string Url)>();
        var missing = panelPages.Where(p => !linked.Contains(p.Url)).ToList();
        if (missing.Count > 0)
        {
            // Beside the panel pages that are there, wherever the administrator put them.
            var neighbour = menus.FirstOrDefault(m => panelPages.Any(p => p.Url.Equals(m.Url, StringComparison.OrdinalIgnoreCase)));
            var parentId = neighbour?.ParentId ?? menus.FirstOrDefault(m => m.Url is null && m.Title == "Admin")?.Id;
            if (neighbour is null && parentId is null && !dryRun)
            {
                parentId = (await admin.CreateAsync(AccessSnapshot.System, new MenuInput { Title = "Admin", Icon = "icon-server" }, ct)).Id;
            }

            foreach (var page in missing)
            {
                await AddAsync(page.Title, page.Icon, page.Url, parentId);
            }
        }

        foreach (var page in pages)
        {
            // "/admin/posts/create" is reached from "/admin/posts": only the first page of a section gets an item.
            if (linked.Contains(page.TrimEnd('/'))
                || pages.Any(p => p != paths.Dashboard && p.Length < page.Length && IsUnder(page, p)))
            {
                continue;
            }

            var name = page.Equals(paths.Dashboard, StringComparison.OrdinalIgnoreCase) ? "Dashboard" : page[(page.LastIndexOf('/') + 1)..].Replace('-', ' ');
            await AddAsync(name.Length > 1 ? char.ToUpperInvariant(name[0]) + name[1..] : name, "icon-file-alt", page, null);
        }

        Out.WriteLine(added == 0 ? "superadmin: the menu has every page."
            : dryRun ? $"superadmin: {Count(added, "menu item")} would be added."
            : $"superadmin: added {Count(added, "menu item")}. Each user sees only those they may open.");

        async Task AddAsync(string title, string icon, string url, int? parentId)
        {
            Out.WriteLine($"  + {title}  {url}");
            added++;
            if (!dryRun)
            {
                await admin.CreateAsync(AccessSnapshot.System, new MenuInput
                {
                    Title = title, Icon = icon, Url = url, ParentId = parentId,
                    RoleIds = SuperAdminInitializer.IsForSuperAdmins(url, paths) ? adminRoles : new List<int>(),
                }, ct);
            }
        }
    }

    /// <summary>Adds a permission for each endpoint that no URL rule covers. It never changes an existing permission: roles have those already.</summary>
    private static async Task PermissionsAsync(IServiceProvider services, string[] args, IEnumerable<EndpointDataSource>? endpoints, CancellationToken ct)
    {
        var dryRun = Flag(args, "--dry-run");
        await SuperAdminInitializer.InitializeAsync(services, ct);

        var discovery = services.GetRequiredService<RouteDiscoveryService>();

        // The change history is for administrators, whatever permissions say.
        var history = services.GetRequiredService<SuperAdminRequestClassifier>().Paths.History;
        var uncovered = (await discovery.ListAsync(AppEndpoints(endpoints), onlyProtected: true, ct))
            .Where(e => e.IsUncovered && !(e.Pattern + "/").StartsWith(history + "/", StringComparison.OrdinalIgnoreCase)).ToList();

        await using var scope = services.CreateAsyncScope();
        var permissions = scope.ServiceProvider.GetRequiredService<PermissionAdminService>();
        var existing = (await permissions.ListAsync(ct: ct)).Select(p => p.Slug).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        foreach (var group in uncovered.GroupBy(e => discovery.Suggest(e)))
        {
            var rules = group
                .Select(e => new RouteInput { Methods = e.Methods == "ANY" ? "" : e.Methods, Pattern = e.Pattern })
                .ToList();
            var text = string.Join("; ", rules.Select(r => RouteRuleParser.Format(r.Methods, r.Pattern)));
            if (existing.Contains(group.Key.Slug))
            {
                Out.WriteLine($"  ! {group.Key.Slug} exists, but does not cover: {text}");
                continue;
            }

            Out.WriteLine($"  + {group.Key.Slug}  {text}");
            added++;
            if (!dryRun)
            {
                await permissions.CreateAsync(
                    AccessSnapshot.System,
                    new PermissionInput { Name = group.Key.Name, Slug = group.Key.Slug, GroupName = group.Key.Group, Routes = rules },
                    ct);
            }
        }

        Out.WriteLine(added == 0 ? "superadmin: no permissions to add."
            : dryRun ? $"superadmin: {Count(added, "permission")} would be added."
            : $"superadmin: added {Count(added, "permission")}. Give them to roles on the page Roles.");
    }

    private static async Task ExportSeedAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        await SuperAdminInitializer.InitializeAsync(services, ct);
        var withUsers = Flag(args, "--users");
        var json = (await SeedFile.ExportAsync(services, withUsers, ct)).ToJson();
        if (Option(args, "--output") is not { } output)
        {
            Out.Write(json);
            return;
        }

        await File.WriteAllTextAsync(output, json, new UTF8Encoding(false), ct);
        Err.WriteLine($"superadmin: wrote {output}" + (withUsers ? ". It holds password hashes: keep it out of source control." : ""));
    }

    private static async Task ImportSeedAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        var path = Option(args, "--file") ?? throw new InvalidOperationException("Name the file: superadmin import-seed --file <file>");
        var file = SeedFile.Parse(await File.ReadAllTextAsync(path, ct));
        await SuperAdminInitializer.InitializeAsync(services, ct);
        var added = await file.ImportAsync(services, ct);
        foreach (var row in added)
        {
            Out.WriteLine("  + " + row);
        }

        Out.WriteLine(added.Count == 0 ? "superadmin: the database has every row of the file." : $"superadmin: added {Count(added.Count, "row")}.");
    }

    private static IEnumerable<Microsoft.AspNetCore.Http.Endpoint> AppEndpoints(IEnumerable<EndpointDataSource>? sources)
    {
        var endpoints = (sources ?? Array.Empty<EndpointDataSource>()).SelectMany(s => s.Endpoints).ToList();
        return endpoints.Count > 0
            ? endpoints
            : throw new InvalidOperationException("The app has no endpoints yet. In Program.cs, call RunSuperAdminCommandAsync(args) after MapSuperAdmin() and your own Map... calls.");
    }

    private static string Count(int number, string noun) => number == 1 ? "1 " + noun : $"{number} {noun}s";

    private static bool IsUnder(string path, string parent) =>
        path.Equals(parent, StringComparison.OrdinalIgnoreCase) || path.StartsWith(parent.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);
}
