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
    private readonly SuperAdminDbContext _db;

    public SuperAdminQueries(SuperAdminDbContext db) => _db = db;

    public async Task<DashboardStats> GetDashboardAsync(CancellationToken ct = default) =>
        new(
            await _db.Users.CountAsync(ct),
            await _db.Users.CountAsync(u => u.IsActive, ct),
            await _db.Roles.CountAsync(ct),
            await _db.Permissions.CountAsync(ct),
            await _db.Menus.CountAsync(ct),
            await _db.OperationLogs.AsNoTracking().OrderByDescending(l => l.Id).Take(8).ToListAsync(ct));

    public async Task<PagedResult<SaOperationLog>> ListLogsAsync(LogFilter filter, CancellationToken ct = default)
    {
        var page = Math.Max(1, filter.Page);
        var size = Math.Clamp(filter.PageSize, 10, 200);
        var query = _db.OperationLogs.AsNoTracking();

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

        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(l => l.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<SaOperationLog>(items, total, page, size);
    }

    /// <summary>Deletes log rows older than <paramref name="days"/> days. Returns the number of deleted rows.</summary>
    public Task<int> PurgeLogsAsync(int days, CancellationToken ct = default)
    {
        var cutoff = DateTime.UtcNow.AddDays(-Math.Max(0, days));
        return _db.OperationLogs.Where(l => l.CreatedAt < cutoff).ExecuteDeleteAsync(ct);
    }

    public async Task<IReadOnlyList<SaPermission>> AllPermissionsAsync(CancellationToken ct = default) =>
        (await _db.Permissions.AsNoTracking().ToListAsync(ct))
            .OrderBy(p => p.GroupName ?? "~").ThenBy(p => p.Slug, StringComparer.Ordinal).ToList();

    public async Task<IReadOnlyList<SaUser>> AllUsersAsync(CancellationToken ct = default) =>
        await _db.Users.AsNoTracking().OrderBy(u => u.UserName).ToListAsync(ct);
}
