using Microsoft.EntityFrameworkCore;

namespace SuperAdmin.Rbac.Data;

/// <summary>The database families the plugin has provider-specific SQL for.</summary>
internal enum DatabaseKind
{
    Other,
    SqlServer,
    PostgreSql,
    MySql,
    Oracle,
    Sqlite,
}

internal static class DatabaseProvider
{
    /// <summary>
    /// Microsoft.EntityFrameworkCore.SqlServer, Npgsql.EntityFrameworkCore.PostgreSQL,
    /// MySql.EntityFrameworkCore / Pomelo.EntityFrameworkCore.MySql, Oracle.EntityFrameworkCore, Microsoft.EntityFrameworkCore.Sqlite.
    /// </summary>
    public static DatabaseKind Of(string? providerName)
    {
        var p = providerName ?? "";
        if (p.EndsWith(".SqlServer", StringComparison.Ordinal))
        {
            return DatabaseKind.SqlServer;
        }

        if (p.Contains("PostgreSQL", StringComparison.OrdinalIgnoreCase))
        {
            return DatabaseKind.PostgreSql;
        }

        if (p.Contains("MySql", StringComparison.OrdinalIgnoreCase))
        {
            return DatabaseKind.MySql;
        }

        if (p.StartsWith("Oracle.", StringComparison.Ordinal))
        {
            return DatabaseKind.Oracle;
        }

        return p.EndsWith(".Sqlite", StringComparison.Ordinal) ? DatabaseKind.Sqlite : DatabaseKind.Other;
    }

    public static DatabaseKind Of(DbContext db) => Of(db.Database.ProviderName);
}
