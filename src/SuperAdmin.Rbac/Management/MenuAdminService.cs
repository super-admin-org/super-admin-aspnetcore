using Microsoft.EntityFrameworkCore;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Caching;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Events;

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

/// <summary>One item of a new menu order, with the items inside it.</summary>
public sealed class MenuOrderItem
{
    public int Id { get; set; }
    public List<MenuOrderItem>? Children { get; set; }
}

/// <summary>Menu management. Every write clears the access cache. One DbContext per call.</summary>
public sealed class MenuAdminService
{
    private static readonly string[] Targets = { "_self", "_blank" };

    private readonly IDbContextFactory<SuperAdminDbContext> _dbs;
    private readonly IRbacCache _cache;
    private readonly SuperAdminEventDispatcher _events;
    private readonly TimeProvider _time;

    public MenuAdminService(IDbContextFactory<SuperAdminDbContext> dbs, IRbacCache cache, SuperAdminEventDispatcher events, TimeProvider time)
    {
        _dbs = dbs;
        _cache = cache;
        _events = events;
        _time = time;
    }

    public async Task<SaMenu?> GetAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return await db.Menus.AsNoTracking().Include(m => m.Roles).FirstOrDefaultAsync(m => m.Id == id, ct);
    }

    public async Task<SaMenu> CreateAsync(AccessSnapshot actor, MenuInput input, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var now = _time.GetUtcNow().UtcDateTime;
        var menu = new SaMenu { CreatedAt = now, UpdatedAt = now };
        await ApplyAsync(db, menu, input, ct);
        if (input.SortOrder == 0)
        {
            menu.SortOrder = (await db.Menus.Where(m => m.ParentId == menu.ParentId).MaxAsync(m => (int?)m.SortOrder, ct) ?? 0) + 1;
        }

        db.Menus.Add(menu);
        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        await RaiseAsync(ChangeKind.Created, menu.Id, menu.Title, actor, ct);
        return menu;
    }

    public async Task UpdateAsync(AccessSnapshot actor, int id, MenuInput input, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var menu = await db.Menus.Include(m => m.Roles).FirstOrDefaultAsync(m => m.Id == id, ct)
                   ?? throw new SuperAdminValidationException("Menu item not found.");

        if (input.ParentId is int parentId)
        {
            var parents = await db.Menus.AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.ParentId, ct);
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

        await ApplyAsync(db, menu, input, ct);
        menu.UpdatedAt = _time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        await RaiseAsync(ChangeKind.Updated, menu.Id, menu.Title, actor, ct);
    }

    /// <summary>Deletes the item and all of its descendants. Returns the number of deleted items.</summary>
    public async Task<int> DeleteAsync(AccessSnapshot actor, int id, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var all = await db.Menus.ToListAsync(ct);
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
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            foreach (var m in doomed)
            {
                m.ParentId = null;
            }

            await db.SaveChangesAsync(ct);
            db.Menus.RemoveRange(doomed);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        });

        await _cache.InvalidateAsync(ct);
        foreach (var m in doomed)
        {
            await RaiseAsync(ChangeKind.Deleted, m.Id, m.Title, actor, ct);
        }

        return doomed.Count;
    }

    /// <summary>Moves an item one position up or down among its siblings.</summary>
    public async Task MoveAsync(AccessSnapshot actor, int id, bool up, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var item = await db.Menus.FirstOrDefaultAsync(m => m.Id == id, ct)
                   ?? throw new SuperAdminValidationException("Menu item not found.");
        var siblings = await db.Menus.Where(m => m.ParentId == item.ParentId)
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

        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        await RaiseAsync(ChangeKind.Updated, item.Id, item.Title, actor, ct);
    }

    /// <summary>
    /// Saves the order and the parents of the whole menu at once. <paramref name="tree"/> must hold every item exactly once,
    /// so an order made from an old copy of the menu cannot drop the items that someone else added meanwhile.
    /// </summary>
    public async Task ReorderAsync(AccessSnapshot actor, IReadOnlyList<MenuOrderItem> tree, CancellationToken ct = default)
    {
        var places = new Dictionary<int, (int? ParentId, int SortOrder)>();
        var complete = Place(tree, null);

        await using var db = await _dbs.CreateDbContextAsync(ct);
        var menus = await db.Menus.ToListAsync(ct);
        if (!complete || menus.Count != places.Count || menus.Any(m => !places.ContainsKey(m.Id)))
        {
            throw new SuperAdminValidationException("The menu changed since you opened this page. Reload it and move the items again.");
        }

        var now = _time.GetUtcNow().UtcDateTime;
        var changed = menus.Where(m => (m.ParentId, m.SortOrder) != places[m.Id]).ToList();
        foreach (var menu in changed)
        {
            (menu.ParentId, menu.SortOrder) = places[menu.Id];
            menu.UpdatedAt = now;
        }

        if (changed.Count == 0)
        {
            return;
        }

        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        foreach (var menu in changed)
        {
            await RaiseAsync(ChangeKind.Updated, menu.Id, menu.Title, actor, ct);
        }

        bool Place(IReadOnlyList<MenuOrderItem> items, int? parentId)
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (!places.TryAdd(items[i].Id, (parentId, i + 1)) || !Place(items[i].Children ?? new List<MenuOrderItem>(), items[i].Id))
                {
                    return false; // the same item twice
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Shows or hides an item, with everything inside it, in the menu of every user (super admins too).
    /// Hiding does not protect the page: that is what permissions are for.
    /// </summary>
    public async Task<SaMenu> SetActiveAsync(AccessSnapshot actor, int id, bool active, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var item = await db.Menus.FirstOrDefaultAsync(m => m.Id == id, ct)
                   ?? throw new SuperAdminValidationException("Menu item not found.");
        if (item.IsActive == active)
        {
            return item;
        }

        item.IsActive = active;
        item.UpdatedAt = _time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        await RaiseAsync(ChangeKind.Updated, item.Id, item.Title, actor, ct);
        return item;
    }

    private Task RaiseAsync(ChangeKind kind, int id, string title, AccessSnapshot actor, CancellationToken ct) =>
        _events.MenuChangedAsync(new MenuChangedEvent(kind, id, title, EventActor.From(actor), _time.GetUtcNow()), ct);

    private static async Task ApplyAsync(SuperAdminDbContext db, SaMenu menu, MenuInput input, CancellationToken ct)
    {
        if (input.ParentId is int parentId && !await db.Menus.AnyAsync(m => m.Id == parentId, ct))
        {
            throw new SuperAdminValidationException("Parent menu item not found.");
        }

        if (input.PermissionId is int permissionId && !await db.Permissions.AnyAsync(p => p.Id == permissionId, ct))
        {
            throw new SuperAdminValidationException("Permission not found.");
        }

        var roleIds = input.RoleIds?.Distinct().ToList() ?? new List<int>();
        if (roleIds.Count > 0)
        {
            roleIds = await db.Roles.Where(r => roleIds.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);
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
