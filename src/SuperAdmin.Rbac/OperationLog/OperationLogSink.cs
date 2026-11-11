using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;

namespace SuperAdmin.Rbac.OperationLog;

/// <summary>
/// Destination of operation log entries. Entries are written in batches by a background service,
/// so the request is not slowed down. Register your own to write to your audit table:
/// <code>services.AddScoped&lt;IOperationLogSink, MyAuditSink&gt;();</code>
/// Sinks are additive: the built-in database sink keeps writing to <c>sa_operation_logs</c>
/// unless <c>OperationLog:WriteToDatabase</c> is false. Secrets in the input are already redacted.
/// </summary>
public interface IOperationLogSink
{
    Task WriteAsync(IReadOnlyList<SaOperationLog> entries, CancellationToken ct);
}

/// <summary>Writes entries to the plugin's <c>sa_operation_logs</c> table.</summary>
internal sealed class DatabaseOperationLogSink : IOperationLogSink
{
    private readonly IDbContextFactory<SuperAdminDbContext> _dbs;
    private readonly IOptionsMonitor<SuperAdminOptions> _options;

    public DatabaseOperationLogSink(IDbContextFactory<SuperAdminDbContext> dbs, IOptionsMonitor<SuperAdminOptions> options)
    {
        _dbs = dbs;
        _options = options;
    }

    public async Task WriteAsync(IReadOnlyList<SaOperationLog> entries, CancellationToken ct)
    {
        if (!_options.CurrentValue.OperationLog.WriteToDatabase || entries.Count == 0)
        {
            return;
        }

        await using var db = await _dbs.CreateDbContextAsync(ct);

        // Copies, so a sink that runs later can still read the entries unchanged (EF sets Id on insert).
        db.OperationLogs.AddRange(entries.Select(e => new SaOperationLog
        {
            UserId = e.UserId,
            UserName = e.UserName,
            Method = e.Method,
            Path = e.Path,
            QueryString = e.QueryString,
            Ip = e.Ip,
            UserAgent = e.UserAgent,
            Input = e.Input,
            StatusCode = e.StatusCode,
            DurationMs = e.DurationMs,
            CreatedAt = e.CreatedAt,
        }));
        await db.SaveChangesAsync(ct);
    }
}
