using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;

namespace SuperAdmin.Rbac.Management;

public sealed record DashboardStats(int Users, int ActiveUsers, int Roles, int Permissions, int MenuItems, IReadOnlyList<SaOperationLog> RecentOperations);

public sealed class LogFilter
{
    public string? User { get; set; }
    public string? Method { get; set; }
    public string? Path { get; set; }
    public string? Ip { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 30;
}

/// <summary>Read-only queries for the dashboard and the operation log.</summary>
public sealed class SuperAdminQueries
{
    private readonly IDbContextFactory<SuperAdminDbContext> _dbs;
    private readonly TimeProvider _time;

    public SuperAdminQueries(IDbContextFactory<SuperAdminDbContext> dbs, TimeProvider time)
    {
        _dbs = dbs;
        _time = time;
    }

    public async Task<DashboardStats> GetDashboardAsync(CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return new(
            await db.Users.CountAsync(ct),
            await db.Users.CountAsync(u => u.IsActive, ct),
            await db.Roles.CountAsync(ct),
            await db.Permissions.CountAsync(ct),
            await db.Menus.CountAsync(ct),
            await db.OperationLogs.AsNoTracking().OrderByDescending(l => l.Id).Take(8).ToListAsync(ct));
    }

    public async Task<PagedResult<SaOperationLog>> ListLogsAsync(LogFilter filter, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var page = Math.Max(1, filter.Page);
        var size = Math.Clamp(filter.PageSize, 10, 200);
        var query = Filtered(db, filter);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(l => l.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<SaOperationLog>(items, total, page, size);
    }

    /// <summary>Every entry of the filter, newest first, one row at a time (the filter's page is ignored).</summary>
    public async IAsyncEnumerable<SaOperationLog> StreamLogsAsync(LogFilter filter, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        await foreach (var entry in Filtered(db, filter).OrderByDescending(l => l.Id).AsAsyncEnumerable().WithCancellation(ct))
        {
            yield return entry;
        }
    }

    private static IQueryable<SaOperationLog> Filtered(SuperAdminDbContext db, LogFilter filter)
    {
        var query = db.OperationLogs.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(filter.User))
        {
            var u = filter.User.Trim();
            query = query.Where(l => l.UserName != null && l.UserName.Contains(u));
        }

        if (!string.IsNullOrWhiteSpace(filter.Method))
        {
            var m = filter.Method.Trim().ToUpperInvariant();
            query = query.Where(l => l.Method == m);
        }

        if (!string.IsNullOrWhiteSpace(filter.Path))
        {
            var p = filter.Path.Trim();
            query = query.Where(l => l.Path.Contains(p));
        }

        if (!string.IsNullOrWhiteSpace(filter.Ip))
        {
            var ip = filter.Ip.Trim();
            query = query.Where(l => l.Ip == ip);
        }

        return query;
    }

    /// <summary>Deletes log rows older than <paramref name="days"/> days. Returns the number of deleted rows.</summary>
    public async Task<int> PurgeLogsAsync(int days, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var cutoff = _time.GetUtcNow().UtcDateTime.AddDays(-Math.Max(0, days));
        return await db.OperationLogs.Where(l => l.CreatedAt < cutoff).ExecuteDeleteAsync(ct);
    }

    public async Task<IReadOnlyList<SaPermission>> AllPermissionsAsync(CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return (await db.Permissions.AsNoTracking().ToListAsync(ct))
            .OrderBy(p => p.GroupName ?? "~").ThenBy(p => p.Slug, StringComparer.Ordinal).ToList();
    }

    /// <summary>The names of these users, by their IDs.</summary>
    internal async Task<IReadOnlyDictionary<int, string>> UserNamesAsync(IReadOnlyCollection<int> ids, CancellationToken ct)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var names = new Dictionary<int, string>();
        foreach (var part in ids.Chunk(500))
        {
            foreach (var user in await db.Users.AsNoTracking().Where(u => part.Contains(u.Id)).Select(u => new { u.Id, u.DisplayName, u.UserName }).ToListAsync(ct))
            {
                names[user.Id] = user.DisplayName.Length > 0 ? user.DisplayName : user.UserName;
            }
        }

        return names;
    }

    public async Task<IReadOnlyList<SaUser>> AllUsersAsync(CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return await db.Users.AsNoTracking().OrderBy(u => u.UserName).ToListAsync(ct);
    }
}
