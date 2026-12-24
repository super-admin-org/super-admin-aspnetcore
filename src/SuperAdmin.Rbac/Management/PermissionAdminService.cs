using Microsoft.EntityFrameworkCore;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Caching;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Events;
using SuperAdmin.Rbac.Hierarchy;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.Management;

public sealed class RouteInput
{
    /// <summary>Comma-separated HTTP methods. Empty means any method.</summary>
    public string Methods { get; set; } = "";

    /// <summary>App-relative path pattern, for example <c>/admin/posts/{id}/edit</c> or <c>/admin/posts/*</c>.</summary>
    public string Pattern { get; set; } = "";
}

public sealed class PermissionInput
{
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string? GroupName { get; set; }
    public string? Description { get; set; }
    public List<RouteInput> Routes { get; set; } = new();
}

/// <summary>
/// Permission management. Changing permissions can widen access, so only super administrators
/// (or holders of the <c>*</c> permission) may create, edit or delete them.
/// </summary>
public sealed class PermissionAdminService
{
    private readonly IDbContextFactory<SuperAdminDbContext> _dbs;
    private readonly IRbacCache _cache;
    private readonly SuperAdminEventDispatcher _events;
    private readonly TimeProvider _time;
    private readonly IPanelSettings _settings;

    public PermissionAdminService(
        IDbContextFactory<SuperAdminDbContext> dbs, IRbacCache cache, SuperAdminEventDispatcher events, TimeProvider time, IPanelSettings settings)
    {
        _dbs = dbs;
        _cache = cache;
        _events = events;
        _time = time;
        _settings = settings;
    }

    /// <summary>With the user hierarchy on, only a super administrator changes a permission that the admin has too.</summary>
    internal async Task<bool> CanChangeAsync(AccessSnapshot actor, int id, CancellationToken ct) =>
        actor.IsSuperAdmin || !(await _settings.GetAsync(ct)).Hierarchy.Enabled || (!actor.HasWildcard && !actor.PermissionIds.Contains(id));

    private async Task EnsureChangeableAsync(AccessSnapshot actor, int id, CancellationToken ct)
    {
        EnsureAllowed(actor);
        if (!await CanChangeAsync(actor, id, ct))
        {
            throw new SuperAdminValidationException(HierarchyRules.DeniedPermission);
        }
    }

    public async Task<IReadOnlyList<SaPermission>> ListAsync(string? search = null, string? group = null, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var query = db.Permissions.AsNoTracking().Include(p => p.Routes).AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            // UPPER on both sides: case-insensitive on every database (PostgreSQL and Oracle compare case-sensitively).
            var s = search.Trim().ToUpperInvariant();
            query = query.Where(p => p.Slug.ToUpper().Contains(s) || p.Name.ToUpper().Contains(s));
        }

        if (!string.IsNullOrWhiteSpace(group))
        {
            query = query.Where(p => p.GroupName == group);
        }

        var list = await query.ToListAsync(ct);
        return list.OrderBy(p => p.GroupName ?? "~").ThenBy(p => p.Slug, StringComparer.Ordinal).ToList();
    }

    public async Task<IReadOnlyList<string>> GroupsAsync(CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return await db.Permissions.AsNoTracking()
            .Where(p => p.GroupName != null)
            .Select(p => p.GroupName!)
            .Distinct()
            .OrderBy(g => g)
            .ToListAsync(ct);
    }

    public async Task<SaPermission?> GetAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return await db.Permissions.AsNoTracking().Include(p => p.Routes).FirstOrDefaultAsync(p => p.Id == id, ct);
    }

    public async Task<SaPermission> CreateAsync(AccessSnapshot actor, PermissionInput input, CancellationToken ct = default)
    {
        EnsureAllowed(actor);
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var slug = Rules.Slug(input.Slug, 150);
        if (await db.Permissions.AnyAsync(p => p.Slug == slug, ct))
        {
            throw new SuperAdminValidationException($"A permission with slug '{slug}' already exists.");
        }

        var now = _time.GetUtcNow().UtcDateTime;
        var permission = new SaPermission
        {
            CreatedAt = now,
            UpdatedAt = now,
            Name = Rules.RequireText(input.Name, "Name", 100),
            Slug = slug,
            GroupName = Rules.OptionalText(input.GroupName, "Group", 100),
            Description = Rules.OptionalText(input.Description, "Description", 500),
        };
        permission.Routes.AddRange(ValidateRoutes(input.Routes));

        db.Permissions.Add(permission);
        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        await RaiseAsync(ChangeKind.Created, permission, actor, ct);
        return permission;
    }

    public async Task UpdateAsync(AccessSnapshot actor, int id, PermissionInput input, CancellationToken ct = default)
    {
        await EnsureChangeableAsync(actor, id, ct);
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var permission = await db.Permissions.Include(p => p.Routes).FirstOrDefaultAsync(p => p.Id == id, ct)
                         ?? throw new SuperAdminValidationException("Permission not found.");

        var slug = permission.IsSystem ? permission.Slug : Rules.Slug(input.Slug, 150);
        if (await db.Permissions.AnyAsync(p => p.Slug == slug && p.Id != id, ct))
        {
            throw new SuperAdminValidationException($"A permission with slug '{slug}' already exists.");
        }

        var routes = ValidateRoutes(input.Routes);
        permission.Name = Rules.RequireText(input.Name, "Name", 100);
        permission.Slug = slug;
        permission.GroupName = Rules.OptionalText(input.GroupName, "Group", 100);
        permission.Description = Rules.OptionalText(input.Description, "Description", 500);
        var same = permission.Routes.OrderBy(r => r.SortOrder).ThenBy(r => r.Id).Select(r => (r.HttpMethods, r.PathPattern))
            .SequenceEqual(routes.Select(r => (r.HttpMethods, r.PathPattern)));
        if (!same)
        {
            permission.Routes.Clear();
            permission.Routes.AddRange(routes);
        }

        permission.UpdatedAt = _time.GetUtcNow().UtcDateTime;

        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        await RaiseAsync(ChangeKind.Updated, permission, actor, ct);
    }

    public async Task DeleteAsync(AccessSnapshot actor, int id, CancellationToken ct = default)
    {
        await EnsureChangeableAsync(actor, id, ct);
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var permission = await db.Permissions
            .Include(p => p.Routes)
            .Include(p => p.Roles)
            .Include(p => p.Users)
            .AsSplitQuery()
            .FirstOrDefaultAsync(p => p.Id == id, ct)
            ?? throw new SuperAdminValidationException("Permission not found.");
        if (permission.IsSystem)
        {
            throw new SuperAdminValidationException("System permissions cannot be deleted.");
        }

        // The menu items lose their permission. The database would do it by itself, but then the change history would not know.
        foreach (var menu in await db.Menus.Where(m => m.PermissionId == id).ToListAsync(ct))
        {
            menu.PermissionId = null;
        }

        db.Permissions.Remove(permission);
        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        await RaiseAsync(ChangeKind.Deleted, permission, actor, ct);
    }

    private Task RaiseAsync(ChangeKind kind, SaPermission permission, AccessSnapshot actor, CancellationToken ct) =>
        _events.PermissionChangedAsync(new PermissionChangedEvent(kind, permission.Id, permission.Slug, EventActor.From(actor), _time.GetUtcNow()), ct);

    private static void EnsureAllowed(AccessSnapshot actor)
    {
        if (!actor.IsSuperAdmin && !actor.HasWildcard)
        {
            throw new SuperAdminValidationException("Only super administrators can create, change or delete permissions.");
        }
    }

    private static List<SaPermissionRoute> ValidateRoutes(IEnumerable<RouteInput>? routes)
    {
        var result = new List<SaPermissionRoute>();
        var order = 0;
        foreach (var route in routes ?? Enumerable.Empty<RouteInput>())
        {
            var pattern = route.Pattern?.Trim() ?? "";
            if (pattern.Length == 0)
            {
                continue;
            }

            if (!RoutePatternCompiler.TryValidate(pattern, out var error))
            {
                throw new SuperAdminValidationException(error!);
            }

            var methods = (route.Methods ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(m => m.ToUpperInvariant())
                .Where(m => m != "ANY")
                .ToList();
            var invalid = methods.FirstOrDefault(m => !RouteRuleParser.AllowedMethods.Contains(m));
            if (invalid is not null)
            {
                throw new SuperAdminValidationException($"Unknown HTTP method '{invalid}'.");
            }

            result.Add(new SaPermissionRoute
            {
                HttpMethods = RouteRuleParser.NormalizeMethods(methods),
                PathPattern = pattern == "*" ? "*" : PathNormalizer.Normalize(pattern),
                SortOrder = order++,
            });
        }

        return result;
    }
}
