using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Caching;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Hierarchy;
using SuperAdmin.Rbac.Settings;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.Data;

/// <summary>
/// The permissions, roles, menu and (optionally) users of a database as a JSON file, to move them to another database.
/// Rows refer to each other by slug, never by id.
/// </summary>
internal sealed class SeedFile
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // a file, not HTML: keep Bangla text readable
    };

    public List<Permission> Permissions { get; set; } = new();
    public List<Role> Roles { get; set; } = new();
    public List<MenuItem> Menu { get; set; } = new();
    public List<User>? Users { get; set; }

    public sealed class Permission
    {
        public string Slug { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Group { get; set; }
        public string? Description { get; set; }

        /// <summary>URL rules in the form of the permission page: <c>GET,POST /admin/posts</c>.</summary>
        public List<string> Rules { get; set; } = new();
    }

    public sealed class Role
    {
        public string Slug { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Description { get; set; }
        public bool SuperAdmin { get; set; }

        /// <summary>Rank in the user hierarchy. Left out when it is 0.</summary>
        public int? Level { get; set; }

        public List<string> Permissions { get; set; } = new();
    }

    public sealed class MenuItem
    {
        public string Title { get; set; } = "";
        public string Icon { get; set; } = "icon-bars";
        public string? Url { get; set; }
        public string? Target { get; set; }
        public string? Permission { get; set; }
        public bool CheckUrlAccess { get; set; } = true;
        public bool Show { get; set; } = true;
        public List<string>? Roles { get; set; }
        public List<MenuItem>? Children { get; set; }
    }

    public sealed class User
    {
        public string UserName { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Email { get; set; }
        public string? AvatarUrl { get; set; }
        public string PasswordHash { get; set; } = "";
        public bool Active { get; set; } = true;
        public bool MustChangePassword { get; set; }

        /// <summary>User name of the user above in the user hierarchy.</summary>
        public string? Parent { get; set; }

        public bool? InheritPermissions { get; set; }
        public bool? InheritRows { get; set; }
        public bool? LimitUsers { get; set; }
        public List<string> Roles { get; set; } = new();
        public List<string>? Permissions { get; set; }
        public Dictionary<string, string>? Attributes { get; set; }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json) + "\n";

    public static SeedFile Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<SeedFile>(json, Json) ?? throw new InvalidOperationException("The seed file is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("The seed file is not valid: " + ex.Message, ex);
        }
    }

    public static async Task<SeedFile> ExportAsync(IServiceProvider services, bool withUsers, CancellationToken ct)
    {
        await using var db = await services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync(ct);
        var permissions = await db.Permissions.AsNoTracking().Include(p => p.Routes).OrderBy(p => p.Id).ToListAsync(ct);
        var roles = await db.Roles.AsNoTracking().Include(r => r.Permissions).OrderBy(r => r.Id).ToListAsync(ct);
        var menus = await db.Menus.AsNoTracking().Include(m => m.Roles).OrderBy(m => m.SortOrder).ThenBy(m => m.Id).ToListAsync(ct);
        var permissionSlugs = permissions.ToDictionary(p => p.Id, p => p.Slug);
        var roleSlugs = roles.ToDictionary(r => r.Id, r => r.Slug);

        var file = new SeedFile
        {
            Permissions = permissions.Select(p => new Permission
            {
                Slug = p.Slug,
                Name = p.Name,
                Group = p.GroupName,
                Description = p.Description,
                Rules = p.Routes.OrderBy(r => r.SortOrder).ThenBy(r => r.Id).Select(r => RouteRuleParser.Format(r.HttpMethods, r.PathPattern)).ToList(),
            }).ToList(),
            Roles = roles.Select(r => new Role
            {
                Slug = r.Slug,
                Name = r.Name,
                Description = r.Description,
                SuperAdmin = r.IsSuperAdmin,
                Level = r.Level == 0 ? null : r.Level,
                Permissions = Slugs(r.Permissions.Select(p => p.PermissionId), permissionSlugs),
            }).ToList(),
            Menu = Items(null),
        };

        if (withUsers)
        {
            var users = await db.Users.AsNoTracking().Include(u => u.Roles).Include(u => u.Permissions).OrderBy(u => u.Id).ToListAsync(ct);
            var userNames = users.ToDictionary(u => u.Id, u => u.UserName);
            file.Users = users.Select(u => new User
            {
                UserName = u.UserName,
                Name = u.DisplayName,
                Email = u.Email,
                AvatarUrl = u.AvatarUrl,
                PasswordHash = u.PasswordHash,
                Active = u.IsActive,
                MustChangePassword = u.MustChangePassword,
                Parent = u.ParentId is int parent ? userNames.GetValueOrDefault(parent) : null,
                InheritPermissions = u.InheritPermissions,
                InheritRows = u.InheritRows,
                LimitUsers = u.LimitUsers,
                Roles = Slugs(u.Roles.Select(r => r.RoleId), roleSlugs),
                Permissions = u.Permissions.Count == 0 ? null : Slugs(u.Permissions.Select(p => p.PermissionId), permissionSlugs),
                Attributes = u.GetAttributes() is { Count: > 0 } attributes ? new Dictionary<string, string>(attributes) : null,
            }).ToList();
        }

        return file;

        List<MenuItem> Items(int? parentId) => menus.Where(m => m.ParentId == parentId).Select(m => new MenuItem
        {
            Title = m.Title,
            Icon = m.Icon,
            Url = m.Url,
            Target = m.Target == "_self" ? null : m.Target,
            Permission = m.PermissionId is int id ? permissionSlugs.GetValueOrDefault(id) : null,
            CheckUrlAccess = m.CheckUrlAccess,
            Show = m.IsActive,
            Roles = m.Roles.Count == 0 ? null : Slugs(m.Roles.Select(r => r.RoleId), roleSlugs),
            Children = Items(m.Id) is { Count: > 0 } children ? children : null,
        }).ToList();
    }

    private static List<string> Slugs(IEnumerable<int> ids, Dictionary<int, string> slugs) =>
        ids.Where(slugs.ContainsKey).Select(id => slugs[id]).Order(StringComparer.Ordinal).ToList();

    /// <summary>
    /// Adds what the database does not have yet, in one transaction. Existing permissions, roles, menu items and users
    /// stay as they are: an import never widens or removes what an administrator set. Returns the added rows.
    /// </summary>
    public async Task<IReadOnlyList<string>> ImportAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var db = await services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync(ct);
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var added = new List<string>();

        var permissions = await db.Permissions.ToDictionaryAsync(p => p.Slug, StringComparer.OrdinalIgnoreCase, ct);
        foreach (var p in Permissions)
        {
            var slug = Rules.Slug(p.Slug, 150);
            if (permissions.ContainsKey(slug))
            {
                continue;
            }

            var order = 0;
            var permission = new SaPermission
            {
                Slug = slug,
                Name = Rules.RequireText(p.Name, "Permission name", 100),
                GroupName = p.Group,
                Description = p.Description,
                CreatedAt = now,
                UpdatedAt = now,
                Routes = RulesOf(p)
                    .Select(r => new SaPermissionRoute { HttpMethods = r.Methods, PathPattern = r.Pattern, SortOrder = order++ }).ToList(),
            };
            db.Permissions.Add(permission);
            permissions[slug] = permission;
            added.Add("permission " + slug);
        }

        var roles = await db.Roles.ToDictionaryAsync(r => r.Slug, StringComparer.OrdinalIgnoreCase, ct);
        foreach (var r in Roles)
        {
            var slug = Rules.Slug(r.Slug, 100);
            if (roles.ContainsKey(slug))
            {
                continue;
            }

            var role = new SaRole
            {
                Slug = slug,
                Name = Rules.RequireText(r.Name, "Role name", 100),
                Description = r.Description,
                IsSuperAdmin = r.SuperAdmin,
                Level = Math.Clamp(r.Level ?? 0, 0, HierarchyRules.HighestLevel),
                CreatedAt = now,
                UpdatedAt = now,
                Permissions = r.Permissions.Distinct().Select(s => new SaRolePermission { Permission = Find(permissions, s, "permission") }).ToList(),
            };
            db.Roles.Add(role);
            roles[slug] = role;
            added.Add("role " + slug);
        }

        var menus = await db.Menus.ToListAsync(ct);
        AddItems(Menu, null, isNew: false);

        if (Users is { Count: > 0 })
        {
            var newUsers = new List<(SaUser User, string? Parent)>();
            var names = (await db.Users.Select(u => u.NormalizedUserName).ToListAsync(ct)).ToHashSet();
            foreach (var u in Users)
            {
                var userName = Rules.RequireText(u.UserName, "User name", 190);
                if (!names.Add(SaUser.Normalize(userName)))
                {
                    continue;
                }

                var user = new SaUser
                {
                    UserName = userName,
                    NormalizedUserName = SaUser.Normalize(userName),
                    DisplayName = Rules.RequireText(u.Name, "Name", 100),
                    Email = u.Email,
                    AvatarUrl = u.AvatarUrl,
                    PasswordHash = Rules.RequireText(u.PasswordHash, "Password hash", 256),
                    IsActive = u.Active,
                    MustChangePassword = u.MustChangePassword,
                    InheritPermissions = u.InheritPermissions,
                    InheritRows = u.InheritRows,
                    LimitUsers = u.LimitUsers,
                    CreatedAt = now,
                    UpdatedAt = now,
                    Roles = u.Roles.Distinct().Select(s => new SaUserRole { Role = Find(roles, s, "role") }).ToList(),
                    Permissions = (u.Permissions ?? new()).Distinct().Select(s => new SaUserPermission { Permission = Find(permissions, s, "permission") }).ToList(),
                };
                user.SetAttributes(u.Attributes?.Select(a => KeyValuePair.Create(a.Key, (string?)a.Value)));
                db.Users.Add(user);
                newUsers.Add((user, u.Parent));
                added.Add("user " + userName);
            }

            if (newUsers.Count > 0)
            {
                // A parent is known by its id, which a new user gets from the database.
                await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
                    await db.SaveChangesAsync(ct);
                    var ids = await db.Users.Select(x => new { x.Id, x.NormalizedUserName }).ToDictionaryAsync(x => x.NormalizedUserName, x => x.Id, ct);
                    foreach (var (user, parent) in newUsers)
                    {
                        user.ParentId = parent is not null && ids.TryGetValue(SaUser.Normalize(parent), out var id) && id != user.Id ? id : null;
                    }

                    await db.SaveChangesAsync(ct);
                    var top = (await UserTree.LoadAsync(db, ct)).Root((await services.GetRequiredService<IPanelSettings>().GetAsync(ct)).Hierarchy.TopUserId);
                    foreach (var (user, _) in newUsers.Where(n => n.User.ParentId is null && n.User.Id != top))
                    {
                        user.ParentId = top;
                    }

                    await db.SaveChangesAsync(ct);
                    if (tx is not null)
                    {
                        await tx.CommitAsync(ct);
                    }
                });
            }
        }

        if (added.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            await services.GetRequiredService<IRbacCache>().InvalidateAsync(ct);
        }

        return added;

        void AddItems(List<MenuItem> items, SaMenu? parent, bool isNew)
        {
            foreach (var item in items)
            {
                var url = Rules.MenuUrl(item.Url);
                var title = Rules.RequireText(item.Title, "Title", 100);

                // A page is the same item wherever an administrator moved it. A heading is the same with the same title and parent.
                var menu = url is null
                    ? isNew ? null : menus.FirstOrDefault(m => m.Url is null && m.ParentId == parent?.Id && string.Equals(m.Title, title, StringComparison.OrdinalIgnoreCase))
                    : menus.FirstOrDefault(m => string.Equals(m.Url, url, StringComparison.OrdinalIgnoreCase));
                var create = menu is null;
                if (menu is null)
                {
                    var siblings = parent is null ? menus.Where(m => m.ParentId is null && m.Parent is null) : isNew ? parent.Children : menus.Where(m => m.ParentId == parent.Id || m.Parent == parent);
                    menu = new SaMenu
                    {
                        Parent = parent,
                        SortOrder = siblings.Select(m => m.SortOrder).DefaultIfEmpty(0).Max() + 1,
                        Title = title,
                        Icon = item.Icon,
                        Url = url,
                        Target = item.Target == "_blank" ? "_blank" : "_self",
                        Permission = item.Permission is null ? null : Find(permissions, item.Permission, "permission"),
                        CheckUrlAccess = item.CheckUrlAccess,
                        IsActive = item.Show,
                        CreatedAt = now,
                        UpdatedAt = now,
                        Roles = (item.Roles ?? new()).Distinct().Select(s => new SaRoleMenu { Role = Find(roles, s, "role") }).ToList(),
                    };
                    db.Menus.Add(menu);
                    menus.Add(menu);
                    added.Add("menu item " + title);
                }

                AddItems(item.Children ?? new(), menu, create);
            }
        }
    }

    private static IReadOnlyList<RouteRuleParser.ParsedRule> RulesOf(Permission permission)
    {
        var rules = RouteRuleParser.ParseLines(string.Join('\n', permission.Rules), out var errors);
        return errors.Count == 0
            ? rules
            : throw new InvalidOperationException($"The permission '{permission.Slug}' has a rule that is not valid. {errors[0]}");
    }

    private static T Find<T>(Dictionary<string, T> rows, string slug, string kind) =>
        rows.TryGetValue(slug, out var row) ? row : throw new InvalidOperationException($"The seed file uses the {kind} '{slug}', but neither the file nor the database has it.");
}
