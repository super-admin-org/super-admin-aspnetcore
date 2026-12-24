using Microsoft.EntityFrameworkCore;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Caching;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Events;
using SuperAdmin.Rbac.Hierarchy;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.Management;

public sealed class RoleInput
{
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string? Description { get; set; }
    public bool IsSuperAdmin { get; set; }

    /// <summary>Rank in the user hierarchy, 0 to 1000000. Null keeps the level on update, and is 0 for a new role.</summary>
    public int? Level { get; set; }

    public List<int> PermissionIds { get; set; } = new();

    /// <summary>Menu items restricted to this role (optional; see menu visibility rules).</summary>
    public List<int> MenuIds { get; set; } = new();
}

public sealed record RoleListItem(
    int Id, string Name, string Slug, string? Description, bool IsSuperAdmin, bool IsSystem, int UserCount, IReadOnlyList<string> Permissions, int Level = 0);

/// <summary>Role management with server-side safety rules. Every write clears the access cache. One DbContext per call.</summary>
public sealed class RoleAdminService
{
    private readonly IDbContextFactory<SuperAdminDbContext> _dbs;
    private readonly IRbacCache _cache;
    private readonly SuperAdminEventDispatcher _events;
    private readonly TimeProvider _time;
    private readonly IPanelSettings _settings;

    public RoleAdminService(
        IDbContextFactory<SuperAdminDbContext> dbs, IRbacCache cache, SuperAdminEventDispatcher events, TimeProvider time, IPanelSettings settings)
    {
        _dbs = dbs;
        _cache = cache;
        _events = events;
        _time = time;
        _settings = settings;
    }

    /// <summary>The hierarchy for a page: what this admin may do, with the tree as it is now.</summary>
    internal async Task<HierarchyRules> RulesForAsync(AccessSnapshot actor, CancellationToken ct)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return await RulesForAsync(db, actor, ct);
    }

    private async Task<HierarchyRules> RulesForAsync(SuperAdminDbContext db, AccessSnapshot actor, CancellationToken ct) =>
        await HierarchyRules.LoadAsync(db, actor, (await _settings.GetAsync(ct)).Hierarchy, ct);

    private static int ValidLevel(int level) => level is >= 0 and <= HierarchyRules.HighestLevel
        ? level
        : throw new SuperAdminValidationException($"Level must be between 0 and {HierarchyRules.HighestLevel}.");

    public async Task<IReadOnlyList<RoleListItem>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return await db.Roles.AsNoTracking()
            .OrderBy(r => r.Id)
            .Select(r => new RoleListItem(
                r.Id, r.Name, r.Slug, r.Description, r.IsSuperAdmin, r.IsSystem,
                r.Users.Count,
                r.Permissions.Select(p => p.Permission!.Name).ToList(),
                r.Level))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<SaRole>> AllAsync(CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return await db.Roles.AsNoTracking().OrderBy(r => r.Name).ToListAsync(ct);
    }

    public async Task<SaRole?> GetAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return await db.Roles.AsNoTracking()
            .Include(r => r.Permissions)
            .Include(r => r.Menus)
            .FirstOrDefaultAsync(r => r.Id == id, ct);
    }

    public async Task<SaRole> CreateAsync(AccessSnapshot actor, RoleInput input, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var name = Rules.RequireText(input.Name, "Name", 100);
        var slug = Rules.Slug(input.Slug, 100);
        await EnsureUniqueAsync(db, name, slug, null, ct);

        if (input.IsSuperAdmin && !actor.IsSuperAdmin)
        {
            throw new SuperAdminValidationException("Only super administrators can create a super administrator role.");
        }

        var permissionIds = await ExistingPermissionIdsAsync(db, input.PermissionIds, ct);
        await Rules.EnsureCanGrantAsync(db, actor, Array.Empty<int>(), permissionIds, ct);
        var hierarchy = await RulesForAsync(db, actor, ct);
        var level = ValidLevel(input.Level ?? 0);
        if (!hierarchy.CanManageRole(input.IsSuperAdmin, level))
        {
            throw new SuperAdminValidationException(HierarchyRules.DeniedRole);
        }

        permissionIds = hierarchy.PermissionsFor(permissionIds, null, self: false);
        var menuIds = await ExistingMenuIdsAsync(db, input.MenuIds, ct);

        var now = _time.GetUtcNow().UtcDateTime;
        var role = new SaRole
        {
            CreatedAt = now,
            UpdatedAt = now,
            Name = name,
            Slug = slug,
            Description = Rules.OptionalText(input.Description, "Description", 500),
            IsSuperAdmin = input.IsSuperAdmin,
            Level = level,
        };
        role.Permissions.AddRange(permissionIds.Select(p => new SaRolePermission { PermissionId = p }));
        role.Menus.AddRange(menuIds.Select(m => new SaRoleMenu { MenuId = m }));

        db.Roles.Add(role);
        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        await RaiseAsync(ChangeKind.Created, role, actor, ct);
        return role;
    }

    public async Task UpdateAsync(AccessSnapshot actor, int id, RoleInput input, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var role = await db.Roles
            .Include(r => r.Permissions)
            .Include(r => r.Menus)
            .FirstOrDefaultAsync(r => r.Id == id, ct)
            ?? throw new SuperAdminValidationException("Role not found.");

        if ((role.IsSuperAdmin || input.IsSuperAdmin) && !actor.IsSuperAdmin)
        {
            throw new SuperAdminValidationException("Only super administrators can change a super administrator role.");
        }

        var hierarchy = await RulesForAsync(db, actor, ct);
        var level = ValidLevel(input.Level ?? role.Level);
        if (!hierarchy.CanManageRole(role) || !hierarchy.CanManageRole(input.IsSuperAdmin, level))
        {
            throw new SuperAdminValidationException(HierarchyRules.DeniedRole);
        }

        var name = Rules.RequireText(input.Name, "Name", 100);
        var slug = role.IsSystem ? role.Slug : Rules.Slug(input.Slug, 100);
        await EnsureUniqueAsync(db, name, slug, id, ct);

        if (role.IsSystem && role.IsSuperAdmin && !input.IsSuperAdmin)
        {
            throw new SuperAdminValidationException("The system administrator role must stay a super administrator role.");
        }

        if (role.IsSuperAdmin && !input.IsSuperAdmin && await Rules.CountActiveSuperAdminsAsync(db, null, id, ct) == 0)
        {
            throw new SuperAdminValidationException("Removing the super administrator flag would leave no active super administrator.");
        }

        var permissionIds = await ExistingPermissionIdsAsync(db, input.PermissionIds, ct);
        var current = role.Permissions.Select(p => p.PermissionId).ToHashSet();
        await Rules.EnsureCanGrantAsync(db, actor, Array.Empty<int>(), permissionIds.Where(p => !current.Contains(p)), ct);
        permissionIds = hierarchy.PermissionsFor(permissionIds, current, self: false);
        var menuIds = await ExistingMenuIdsAsync(db, input.MenuIds, ct);
        var currentMenus = role.Menus.Select(m => m.MenuId).ToHashSet();

        role.Name = name;
        role.Slug = slug;
        role.Description = Rules.OptionalText(input.Description, "Description", 500);
        role.IsSuperAdmin = input.IsSuperAdmin;
        role.Level = level;
        role.Permissions.RemoveAll(p => !permissionIds.Contains(p.PermissionId));
        role.Permissions.AddRange(permissionIds.Where(p => !current.Contains(p)).Select(p => new SaRolePermission { RoleId = id, PermissionId = p }));
        role.Menus.RemoveAll(m => !menuIds.Contains(m.MenuId));
        role.Menus.AddRange(menuIds.Where(m => !currentMenus.Contains(m)).Select(m => new SaRoleMenu { RoleId = id, MenuId = m }));
        role.ConcurrencyStamp = Stamp.New();
        role.UpdatedAt = _time.GetUtcNow().UtcDateTime;

        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        await RaiseAsync(ChangeKind.Updated, role, actor, ct);
    }

    public async Task DeleteAsync(AccessSnapshot actor, int id, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var role = await db.Roles
            .Include(r => r.Users)
            .Include(r => r.Permissions)
            .Include(r => r.Menus)
            .FirstOrDefaultAsync(r => r.Id == id, ct)
            ?? throw new SuperAdminValidationException("Role not found.");

        if (role.IsSystem)
        {
            throw new SuperAdminValidationException("System roles cannot be deleted.");
        }

        if (role.IsSuperAdmin)
        {
            if (!actor.IsSuperAdmin)
            {
                throw new SuperAdminValidationException("Only super administrators can delete a super administrator role.");
            }

            if (await Rules.CountActiveSuperAdminsAsync(db, null, id, ct) == 0)
            {
                throw new SuperAdminValidationException("Deleting this role would leave no active super administrator.");
            }
        }

        if (!(await RulesForAsync(db, actor, ct)).CanManageRole(role))
        {
            throw new SuperAdminValidationException(HierarchyRules.DeniedRole);
        }

        db.Roles.Remove(role);
        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        await RaiseAsync(ChangeKind.Deleted, role, actor, ct);
    }

    private Task RaiseAsync(ChangeKind kind, SaRole role, AccessSnapshot actor, CancellationToken ct) =>
        _events.RoleChangedAsync(new RoleChangedEvent(kind, role.Id, role.Slug, EventActor.From(actor), _time.GetUtcNow()), ct);

    private static async Task EnsureUniqueAsync(SuperAdminDbContext db, string name, string slug, int? exceptId, CancellationToken ct)
    {
        if (await db.Roles.AnyAsync(r => r.Slug == slug && r.Id != exceptId, ct))
        {
            throw new SuperAdminValidationException($"A role with slug '{slug}' already exists.");
        }

        if (await db.Roles.AnyAsync(r => r.Name == name && r.Id != exceptId, ct))
        {
            throw new SuperAdminValidationException($"A role named '{name}' already exists.");
        }
    }

    private static async Task<List<int>> ExistingPermissionIdsAsync(SuperAdminDbContext db, IEnumerable<int>? ids, CancellationToken ct)
    {
        var list = ids?.Distinct().ToList() ?? new List<int>();
        return list.Count == 0 ? list : await db.Permissions.Where(p => list.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct);
    }

    private static async Task<List<int>> ExistingMenuIdsAsync(SuperAdminDbContext db, IEnumerable<int>? ids, CancellationToken ct)
    {
        var list = ids?.Distinct().ToList() ?? new List<int>();
        return list.Count == 0 ? list : await db.Menus.Where(m => list.Contains(m.Id)).Select(m => m.Id).ToListAsync(ct);
    }
}
