using System.Collections.Frozen;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Hierarchy;
using SuperAdmin.Rbac.Menu;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.Caching;

/// <summary>Clears every cached access decision. Call it if you change plugin tables without the management services.</summary>
public interface IRbacCache
{
    Task InvalidateAsync(CancellationToken ct = default);
}

/// <summary>
/// Versioned cache. Every write through the management services sets a new version
/// token (stored in <c>sa_settings</c>), so rules, menus and user snapshots rebuild on the next request.
/// Other app instances notice the new token within <see cref="CacheOptions.VersionCheckSeconds"/>.
/// </summary>
internal sealed class RbacCache : IRbacCache, IDisposable
{
    internal const string VersionKey = "rbac.version";

    private readonly IDbContextFactory<SuperAdminDbContext> _dbs;
    private readonly IOptionsMonitor<SuperAdminOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<RbacCache> _log;
    private readonly MemoryCache _users = new(new MemoryCacheOptions());
    private readonly SemaphoreSlim _versionLock = new(1, 1);
    private readonly SemaphoreSlim _buildLock = new(1, 1);

    private volatile string? _version;
    private long _lastCheck;
    private volatile CompiledRuleSet? _rules;
    private volatile MenuTree? _menu;
    private volatile SettingRows? _settings;

    private sealed record SettingRows(string? Version, IReadOnlyDictionary<string, string> Values);

    public RbacCache(IDbContextFactory<SuperAdminDbContext> dbs, IOptionsMonitor<SuperAdminOptions> options, TimeProvider time, ILogger<RbacCache> log)
    {
        _dbs = dbs;
        _options = options;
        _time = time;
        _log = log;
    }

    public async ValueTask<string> GetVersionAsync(CancellationToken ct)
    {
        var current = _version;
        if (current is not null && !NeedsCheck())
        {
            return current;
        }

        await _versionLock.WaitAsync(ct);
        try
        {
            if (_version is not null && !NeedsCheck())
            {
                return _version;
            }

            await using var db = await _dbs.CreateDbContextAsync(ct);
            var stored = await db.Settings.AsNoTracking()
                .Where(s => s.Key == VersionKey)
                .Select(s => s.Value)
                .FirstOrDefaultAsync(ct);

            _version = stored ?? _version ?? "initial";
            Interlocked.Exchange(ref _lastCheck, _time.GetTimestamp());
            return _version;
        }
        finally
        {
            _versionLock.Release();
        }
    }

    private bool NeedsCheck()
    {
        var seconds = _options.CurrentValue.Cache.VersionCheckSeconds;
        return seconds > 0 && _time.GetElapsedTime(Interlocked.Read(ref _lastCheck)) >= TimeSpan.FromSeconds(seconds);
    }

    public async Task InvalidateAsync(CancellationToken ct = default)
    {
        var next = Stamp.New();
        await using (var db = await _dbs.CreateDbContextAsync(ct))
        {
            var now = _time.GetUtcNow().UtcDateTime;
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == VersionKey, ct);
            if (row is null)
            {
                db.Settings.Add(new SaSetting { Key = VersionKey, Value = next, UpdatedAt = now });
            }
            else
            {
                row.Value = next;
                row.UpdatedAt = now;
            }

            await db.SaveChangesAsync(ct);
        }

        _version = next;
        Interlocked.Exchange(ref _lastCheck, _time.GetTimestamp());
        _rules = null;
        _menu = null;
        _settings = null;
    }

    public async Task<CompiledRuleSet> GetRulesAsync(CancellationToken ct)
    {
        var version = await GetVersionAsync(ct);
        var rules = _rules;
        if (rules is not null && rules.Version == version)
        {
            return rules;
        }

        await _buildLock.WaitAsync(ct);
        try
        {
            rules = _rules;
            if (rules is not null && rules.Version == version)
            {
                return rules;
            }

            await using var db = await _dbs.CreateDbContextAsync(ct);
            var rows = await db.PermissionRoutes.AsNoTracking()
                .OrderBy(r => r.PermissionId).ThenBy(r => r.SortOrder).ThenBy(r => r.Id)
                .Select(r => new { r.PermissionId, Slug = r.Permission!.Slug, r.HttpMethods, r.PathPattern })
                .ToListAsync(ct);

            var compiled = new List<CompiledRouteRule>(rows.Count);
            foreach (var row in rows)
            {
                try
                {
                    // Oracle returns NULL for an empty (any method) value.
                    compiled.Add(new CompiledRouteRule(row.PermissionId, row.Slug, row.HttpMethods ?? "", row.PathPattern));
                }
                catch (FormatException ex)
                {
                    _log.LogWarning("SuperAdmin: ignoring invalid route pattern '{Pattern}' of permission '{Slug}': {Error}", row.PathPattern, row.Slug, ex.Message);
                }
            }

            rules = new CompiledRuleSet(version, compiled);
            _rules = rules;
            return rules;
        }
        finally
        {
            _buildLock.Release();
        }
    }

    public async Task<MenuTree> GetMenuAsync(CancellationToken ct)
    {
        var version = await GetVersionAsync(ct);
        var menu = _menu;
        if (menu is not null && menu.Version == version)
        {
            return menu;
        }

        await using var db = await _dbs.CreateDbContextAsync(ct);
        var rows = await db.Menus.AsNoTracking()
            .OrderBy(m => m.SortOrder).ThenBy(m => m.Id)
            .Select(m => new
            {
                m.Id, m.ParentId, m.SortOrder, m.Title, m.Icon, m.Url, m.Target,
                m.PermissionId, m.CheckUrlAccess, m.IsActive,
                RoleIds = m.Roles.Select(r => r.RoleId).ToList(),
            })
            .ToListAsync(ct);

        var flat = rows.Select(r => new MenuNode
        {
            Id = r.Id,
            ParentId = r.ParentId,
            SortOrder = r.SortOrder,
            Title = r.Title,
            Icon = r.Icon,
            Url = r.Url,
            Target = r.Target,
            PermissionId = r.PermissionId,
            CheckUrlAccess = r.CheckUrlAccess,
            IsActive = r.IsActive,
            RoleIds = r.RoleIds.ToFrozenSet(),
        }).ToList();

        menu = new MenuTree(version, MenuNode.BuildTree(flat));
        _menu = menu;
        return menu;
    }

    /// <summary>The choices of the Panel settings page.</summary>
    public async ValueTask<IReadOnlyDictionary<string, string>> GetSettingsAsync(CancellationToken ct)
    {
        var version = await GetVersionAsync(ct);
        var settings = _settings;
        if (settings is not null && settings.Version == version)
        {
            return settings.Values;
        }

        await using var db = await _dbs.CreateDbContextAsync(ct);
        settings = new SettingRows(version, await PanelRows(db).ToDictionaryAsync(s => s.Key, s => s.Value, ct));
        _settings = settings;
        return settings.Values;
    }

    /// <summary>The settings of the last <see cref="GetSettingsAsync"/>. The guard calls that on every request, so they are up to date in a page.</summary>
    public IReadOnlyDictionary<string, string> CurrentSettings()
    {
        var settings = _settings;
        if (settings is null)
        {
            using var db = _dbs.CreateDbContext();
            settings = new SettingRows(_version, PanelRows(db).ToDictionary(s => s.Key, s => s.Value));
            _settings = settings;
        }

        return settings.Values;
    }

    private static IQueryable<SaSetting> PanelRows(SuperAdminDbContext db) =>
        db.Settings.AsNoTracking().Where(s => s.Key.StartsWith(PanelSettingsService.Prefix));

    public async Task<AccessSnapshot?> GetUserAsync(int userId, CancellationToken ct)
    {
        var version = await GetVersionAsync(ct);
        var hierarchy = HierarchySettings.From(await GetSettingsAsync(ct), _options.CurrentValue.Hierarchy);
        var key = $"user:{userId}:{version}:{hierarchy}";
        if (_users.TryGetValue(key, out AccessSnapshot? cached))
        {
            return cached;
        }

        await using var db = await _dbs.CreateDbContextAsync(ct);
        var snapshot = await LoadSnapshotAsync(db, userId, version, hierarchy, ct);

        _users.Set(key, snapshot, new MemoryCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromMinutes(Math.Max(1, _options.CurrentValue.Cache.UserSnapshotMinutes)),
        });
        return snapshot;
    }

    internal static async Task<AccessSnapshot?> LoadSnapshotAsync(
        SuperAdminDbContext db, int userId, string version, HierarchySettings hierarchy, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.Id, u.UserName, u.DisplayName, u.AvatarUrl, u.Email, u.IsActive, u.MustChangePassword, u.SecurityStamp, u.Attributes, TwoFactorEnabled = u.TwoFactorSecret != null,
                u.ParentId, u.InheritPermissions, u.InheritRows, u.LimitUsers })
            .FirstOrDefaultAsync(ct);
        if (user is null)
        {
            return null;
        }

        var roles = await db.UserRoles.AsNoTracking()
            .Where(x => x.UserId == userId)
            .Select(x => new { x.Role!.Id, x.Role.Slug, x.Role.IsSuperAdmin, x.Role.Level })
            .ToListAsync(ct);

        var permissions = await db.Permissions.AsNoTracking()
            .Where(p => p.Users.Any(up => up.UserId == userId)
                        || p.Roles.Any(rp => rp.Role!.Users.Any(ur => ur.UserId == userId)))
            .Select(p => new { p.Id, p.Slug })
            .ToListAsync(ct);

        var isSuperAdmin = roles.Any(r => r.IsSuperAdmin);
        var inheritedRoles = new HashSet<int>();
        FrozenSet<int>? owners = null;
        if (hierarchy.Enabled && !isSuperAdmin)
        {
            var withPermissions = user.InheritPermissions ?? hierarchy.InheritPermissions;
            var withRows = user.InheritRows ?? hierarchy.InheritRows;
            var below = withPermissions || withRows ? (await UserTree.LoadAsync(db, ct)).Below(userId) : Array.Empty<int>();
            owners = (withRows ? below : Array.Empty<int>()).Append(userId).ToFrozenSet();

            // In parts: Oracle takes at most 1000 values in a list.
            foreach (var ids in withPermissions ? below.Chunk(500) : Enumerable.Empty<int[]>())
            {
                permissions.AddRange(await db.Permissions.AsNoTracking()
                    .Where(p => p.Users.Any(up => ids.Contains(up.UserId))
                                || p.Roles.Any(rp => !rp.Role!.IsSuperAdmin && rp.Role.Users.Any(ur => ids.Contains(ur.UserId))))
                    .Select(p => new { p.Id, p.Slug })
                    .ToListAsync(ct));
                inheritedRoles.UnionWith(await db.UserRoles.AsNoTracking()
                    .Where(x => ids.Contains(x.UserId) && !x.Role!.IsSuperAdmin)
                    .Select(x => x.RoleId)
                    .Distinct()
                    .ToListAsync(ct));
            }
        }

        return new AccessSnapshot
        {
            UserId = user.Id,
            UserName = user.UserName,
            DisplayName = user.DisplayName,
            AvatarUrl = user.AvatarUrl,
            Email = user.Email,
            IsActive = user.IsActive,
            MustChangePassword = user.MustChangePassword,
            SecurityStamp = user.SecurityStamp,
            TwoFactorEnabled = user.TwoFactorEnabled,
            Attributes = UserAttributes.Parse(user.Attributes),
            IsSuperAdmin = isSuperAdmin,
            Level = isSuperAdmin ? int.MaxValue : roles.Select(r => r.Level).DefaultIfEmpty(0).Max(),
            ParentId = user.ParentId,
            LimitUsers = user.LimitUsers,
            RowOwnerIds = owners,
            InheritedRoleIds = inheritedRoles.ToFrozenSet(),
            HasWildcard = permissions.Any(p => p.Slug == SuperAdminDefaults.WildcardPermission),
            RoleIds = roles.Select(r => r.Id).ToFrozenSet(),
            RoleSlugs = roles.Select(r => r.Slug).ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            PermissionIds = permissions.Select(p => p.Id).ToFrozenSet(),
            PermissionSlugs = permissions.Select(p => p.Slug).ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            Version = version,
        };
    }

    public void Dispose()
    {
        _users.Dispose();
        _versionLock.Dispose();
        _buildLock.Dispose();
    }
}
