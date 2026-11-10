using Microsoft.EntityFrameworkCore;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Caching;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;

namespace SuperAdmin.Rbac.Management;

public sealed class MenuInput
{
    public int? ParentId { get; set; }
    public string Title { get; set; } = "";
    public string Icon { get; set; } = "icon-bars";

    /// <summary>App path (<c>/admin/posts</c>), http(s) URL, or empty for a group header.</summary>
    public string? Url { get; set; }

    public string Target { get; set; } = "_self";
    public int? PermissionId { get; set; }
    public bool CheckUrlAccess { get; set; } = true;
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public List<int> RoleIds { get; set; } = new();
}

/// <summary>Menu management. Every write clears the access cache.</summary>
public sealed class MenuAdminService
{
    private static readonly string[] Targets = { "_self", "_blank" };

    private readonly SuperAdminDbContext _db;
    private readonly IRbacCache _cache;

    public MenuAdminService(SuperAdminDbContext db, IRbacCache cache)
    {
        _db = db;
        _cache = cache;
    }

    public Task<SaMenu?> GetAsync(int id, CancellationToken ct = default) =>
        _db.Menus.AsNoTracking().Include(m => m.Roles).FirstOrDefaultAsync(m => m.Id == id, ct);

    public async Task<SaMenu> CreateAsync(AccessSnapshot actor, MenuInput input, CancellationToken ct = default)
    {
        var menu = new SaMenu();
        await ApplyAsync(menu, input, ct);
        if (input.SortOrder == 0)
        {
            menu.SortOrder = (await _db.Menus.Where(m => m.ParentId == menu.ParentId).MaxAsync(m => (int?)m.SortOrder, ct) ?? 0) + 1;
        }

        _db.Menus.Add(menu);
        await _db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        return menu;
    }

    public async Task UpdateAsync(AccessSnapshot actor, int id, MenuInput input, CancellationToken ct = default)
    {
        var menu = await _db.Menus.Include(m => m.Roles).FirstOrDefaultAsync(m => m.Id == id, ct)
                   ?? throw new SuperAdminValidationException("Menu item not found.");

        if (input.ParentId is int parentId)
        {
            var parents = await _db.Menus.AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.ParentId, ct);
            int? cursor = parentId;
            var guard = 0;
            while (cursor is int c && guard++ < 1000)
            {
                if (c == id)
                {
                    throw new SuperAdminValidationException("A menu item cannot be moved under itself or one of its children.");
                }

                cursor = parents.TryGetValue(c, out var next) ? next : null;
            }
        }

        await ApplyAsync(menu, input, ct);
        menu.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
    }

    /// <summary>Deletes the item and all of its descendants. Returns the number of deleted items.</summary>
    public async Task<int> DeleteAsync(AccessSnapshot actor, int id, CancellationToken ct = default)
    {
        var all = await _db.Menus.ToListAsync(ct);
        if (all.All(m => m.Id != id))
        {
            throw new SuperAdminValidationException("Menu item not found.");
        }

        var ids = new HashSet<int> { id };
        bool added;
        do
        {
            added = false;
            foreach (var m in all)
            {
                if (m.ParentId is int p && ids.Contains(p) && ids.Add(m.Id))
                {
                    added = true;
                }
            }
        }
        while (added);

        var doomed = all.Where(m => ids.Contains(m.Id)).ToList();

        // Detach the subtree first (self-referencing FK is RESTRICT), then delete, in one transaction.
        // Runs through the execution strategy so it also works with SQL Server retry-on-failure.
        var strategy = _db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await _db.Database.BeginTransactionAsync(ct);
            foreach (var m in doomed)
            {
                m.ParentId = null;
            }

            await _db.SaveChangesAsync(ct);
            _db.Menus.RemoveRange(doomed);
            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        });

        await _cache.InvalidateAsync(ct);
        return doomed.Count;
    }

    /// <summary>Moves an item one position up or down among its siblings.</summary>
    public async Task MoveAsync(AccessSnapshot actor, int id, bool up, CancellationToken ct = default)
    {
        var item = await _db.Menus.FirstOrDefaultAsync(m => m.Id == id, ct)
                   ?? throw new SuperAdminValidationException("Menu item not found.");
        var siblings = await _db.Menus.Where(m => m.ParentId == item.ParentId)
            .OrderBy(m => m.SortOrder).ThenBy(m => m.Id).ToListAsync(ct);

        var index = siblings.FindIndex(m => m.Id == id);
        var swap = up ? index - 1 : index + 1;
        if (swap < 0 || swap >= siblings.Count)
        {
            return;
        }

        (siblings[index], siblings[swap]) = (siblings[swap], siblings[index]);
        for (var i = 0; i < siblings.Count; i++)
        {
            siblings[i].SortOrder = i + 1;
        }

        await _db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
    }

    private async Task ApplyAsync(SaMenu menu, MenuInput input, CancellationToken ct)
    {
        if (input.ParentId is int parentId && !await _db.Menus.AnyAsync(m => m.Id == parentId, ct))
        {
            throw new SuperAdminValidationException("Parent menu item not found.");
        }

        if (input.PermissionId is int permissionId && !await _db.Permissions.AnyAsync(p => p.Id == permissionId, ct))
        {
            throw new SuperAdminValidationException("Permission not found.");
        }

        var roleIds = input.RoleIds?.Distinct().ToList() ?? new List<int>();
        if (roleIds.Count > 0)
        {
            roleIds = await _db.Roles.Where(r => roleIds.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);
        }

        menu.ParentId = input.ParentId;
        menu.Title = Rules.RequireText(input.Title, "Title", 100);
        menu.Icon = Rules.OptionalText(input.Icon, "Icon", 100) ?? "icon-bars";
        menu.Url = Rules.MenuUrl(input.Url);
        menu.Target = Targets.Contains(input.Target) ? input.Target : "_self";
        menu.PermissionId = input.PermissionId;
        menu.CheckUrlAccess = input.CheckUrlAccess;
        menu.IsActive = input.IsActive;
        if (input.SortOrder != 0)
        {
            menu.SortOrder = input.SortOrder;
        }

        var current = menu.Roles.Select(r => r.RoleId).ToHashSet();
        menu.Roles.RemoveAll(r => !roleIds.Contains(r.RoleId));
        menu.Roles.AddRange(roleIds.Where(r => !current.Contains(r)).Select(r => new SaRoleMenu { RoleId = r, MenuId = menu.Id }));
    }
}
