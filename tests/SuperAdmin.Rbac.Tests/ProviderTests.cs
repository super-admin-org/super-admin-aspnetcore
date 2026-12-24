using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
#if !NO_MYSQL_ORACLE
using Oracle.EntityFrameworkCore.Infrastructure;
#endif
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.Tests;

/// <summary>Skipped unless the environment variable holds a connection string.</summary>
public sealed class DatabaseFactAttribute : FactAttribute
{
    public DatabaseFactAttribute(string variable)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)))
        {
            Skip = $"Set {variable} to a connection string to run this test against a real database.";
        }
    }
}

/// <summary>
/// Runs the plugin against real databases. Each run uses a new table prefix, so a shared test database is fine.
/// <list type="bullet">
/// <item>SA_TEST_SQLSERVER: Server=(localdb)\MSSQLLocalDB;Database=sa_tests;Trusted_Connection=True</item>
/// <item>SA_TEST_POSTGRES: Host=localhost;Database=sa_tests;Username=postgres;Password=...</item>
/// <item>SA_TEST_MYSQL: Server=127.0.0.1;Database=sa_tests;User Id=root;Password=...;Allow User Variables=True</item>
/// <item>SA_TEST_ORACLE: User Id=...;Password=...;Data Source=localhost:1521/FREEPDB1 (also runs Oracle 19 compatibility)</item>
/// </list>
/// </summary>
internal static class ProviderScenario
{
    public static ServiceProvider Build(string provider, string connectionString, string prefix, DatabaseMode mode)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var host = new TestHostEnvironment();
        services.AddSingleton<IHostEnvironment>(host);
        services.AddSingleton<Microsoft.AspNetCore.Hosting.IWebHostEnvironment>(host);
        services.AddSuperAdmin(null, db => Use(db, provider, connectionString), o =>
        {
            o.Database.TablePrefix = prefix;
            o.Database.Mode = mode;
            o.Seed.AdminPassword = "Admin#12345";
            o.Seed.ForcePasswordChange = false;
            o.Cache.VersionCheckSeconds = 0;
        });
        return services.BuildServiceProvider();
    }

    private static void Use(DbContextOptionsBuilder db, string provider, string cs)
    {
        switch (provider)
        {
            case "sqlserver": db.UseSqlServer(cs); break;
            case "postgres": db.UseNpgsql(cs); break;
#if !NO_MYSQL_ORACLE
            case "mysql": db.UseMySQL(cs); break;
            case "oracle": db.UseOracle(cs); break;
            case "oracle19": db.UseOracle(cs, o => o.UseOracleSQLCompatibility(OracleSQLCompatibility.DatabaseVersion19)); break;
#endif
            case "sqlite": db.UseSqlite(cs); break;
            default: throw new ArgumentOutOfRangeException(nameof(provider));
        }
    }

    public static string NewPrefix() => "t" + Guid.NewGuid().ToString("N")[..6] + "_";

    /// <summary>Mode Create on an empty schema, then every feature that touches provider-specific SQL.</summary>
    public static async Task FullFlowAsync(string provider, string cs)
    {
        await using var sp = Build(provider, cs, NewPrefix(), DatabaseMode.Create);
        await SuperAdminInitializer.InitializeAsync(sp, CancellationToken.None);
        await SuperAdminInitializer.InitializeAsync(sp, CancellationToken.None); // idempotent

        using var scope = sp.CreateScope();
        var s = scope.ServiceProvider;
        var users = s.GetRequiredService<UserAdminService>();
        var access = s.GetRequiredService<IAccessService>();
        var system = AccessSnapshot.System;

        // Empty HttpMethods means any method (Oracle stores '' as NULL).
        var permission = await s.GetRequiredService<PermissionAdminService>().CreateAsync(system, new PermissionInput
        {
            Name = "Reports", Slug = "reports",
            Routes = { new RouteInput { Methods = "", Pattern = "/reports/*" }, new RouteInput { Methods = "GET", Pattern = "/orders" } },
        });
        var menu = await s.GetRequiredService<MenuAdminService>().CreateAsync(system, new MenuInput { Title = "Reports", Url = "/reports/all" });
        var role = await s.GetRequiredService<RoleAdminService>().CreateAsync(system, new RoleInput
        {
            Name = "Analyst", Slug = "analyst", PermissionIds = { permission.Id }, MenuIds = { menu.Id },
        });

        var longNote = new string('x', 5000);
        var analyst = await users.CreateAsync(system, new UserInput
        {
            UserName = "Ana", DisplayName = "Ana Analyst", Email = "ana@example.com", Password = "Analyst#12345", RoleIds = { role.Id },
            Attributes = new() { ["employeeId"] = "E-1001", ["note"] = longNote },
        });

        var snapshot = (await access.GetSnapshotAsync(analyst.Id))!;
        Assert.Equal("E-1001", snapshot.Attributes["employeeId"]);
        Assert.Equal(longNote, snapshot.Attributes["note"]);
        Assert.True(await access.CanAccessUrlAsync(snapshot, "POST", "/reports/daily"));
        Assert.True(await access.CanAccessUrlAsync(snapshot, "GET", "/orders"));
        Assert.False(await access.CanAccessUrlAsync(snapshot, "DELETE", "/orders"));
        Assert.Contains((await s.GetRequiredService<PermissionAdminService>().GetAsync(permission.Id))!.Routes, r => r.HttpMethods == "" && r.PathPattern == "/reports/*");

        // Case-insensitive search on every database.
        Assert.Contains((await users.ListAsync("ana analyst")).Items, u => u.Id == analyst.Id);
        Assert.Contains((await users.ListAsync("ANA@EXAMPLE")).Items, u => u.Id == analyst.Id);
        Assert.Contains(await s.GetRequiredService<PermissionAdminService>().ListAsync("REPORTS"), p => p.Id == permission.Id);

        // Import with an explicit id and an ASP.NET Core Identity hash; the next insert must not collide.
        var hasher = new PasswordHasher<SaUser>();
        var lockout = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var imported = await users.CreateAsync(system, new UserInput
        {
            Id = 5000, UserName = "imported", DisplayName = "Imported", PasswordHash = hasher.HashPassword(new SaUser(), "Imported#12345"),
            LockoutEnd = lockout, MustChangePassword = true,
        });
        Assert.Equal(5000, imported.Id);
        var next = await users.CreateAsync(system, new UserInput { UserName = "next", DisplayName = "Next", Password = "Next#123456" });
        Assert.True(next.Id > 5000, $"next id {next.Id}");

        var reloaded = (await users.GetAsync(5000))!;
        Assert.Equal(lockout, reloaded.LockoutEnd);
        Assert.Equal(DateTimeKind.Utc, reloaded.LockoutEnd!.Value.Kind);
        Assert.Equal(DateTimeKind.Utc, reloaded.CreatedAt.Kind);
        Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(reloaded, reloaded.PasswordHash, "Imported#12345"));

        // Update (concurrency token), force logout, delete.
        await users.UpdateAsync(system, next.Id, new UserInput { UserName = "next", DisplayName = "Next Two", RoleIds = { role.Id } });
        await users.ForceLogoutAsync(system, next.Id);
        await users.DeleteAsync(system, next.Id);
        await s.GetRequiredService<RoleAdminService>().UpdateAsync(system, role.Id, new RoleInput { Name = "Analyst", Slug = "analyst", PermissionIds = { permission.Id } });
        await s.GetRequiredService<MenuAdminService>().MoveAsync(system, menu.Id, up: true);
        await s.GetRequiredService<MenuAdminService>().DeleteAsync(system, menu.Id);

        // Operation log purge (ExecuteDelete) and dashboard queries.
        await using (var db = await s.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync())
        {
            db.OperationLogs.Add(new SaOperationLog { Method = "POST", Path = "/old", CreatedAt = DateTime.UtcNow.AddDays(-100) });
            db.OperationLogs.Add(new SaOperationLog { Method = "POST", Path = "/new", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        var queries = s.GetRequiredService<SuperAdminQueries>();
        Assert.Equal(1, await queries.PurgeLogsAsync(30));
        Assert.Equal(1, (await queries.ListLogsAsync(new LogFilter())).Total);
        await queries.GetDashboardAsync();
    }

    /// <summary>The generated script installs, re-runs and upgrades; Mode None then accepts the schema.</summary>
    public static async Task ScriptFlowAsync(string provider, string cs)
    {
        await using var sp = Build(provider, cs, NewPrefix(), DatabaseMode.None);
        var script = sp.GenerateSuperAdminSqlScript();
        await using var db = await sp.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync();
        var creator = db.GetService<IRelationalDatabaseCreator>();
        if (!await creator.ExistsAsync())
        {
            await creator.CreateAsync();
        }

        await RunAsync(db, provider, script);
        await RunAsync(db, provider, script); // safe to run again
        await SuperAdminInitializer.InitializeAsync(sp, CancellationToken.None);

        if (provider == "sqlite")
        {
            return; // SQLite has no ADD COLUMN IF NOT EXISTS: the upgrade statements are comments.
        }

        // A database created by 0.1.x: none of the later columns. Mode None refuses it, the upgrade scripts fix it.
        var users = db.Model.FindEntityType(typeof(SaUser))!;
        var sql = db.GetService<ISqlGenerationHelper>();
        foreach (var column in new[] { "Attributes", "TwoFactorSecret", "TwoFactorRecoveryCodes", "TwoFactorLastStep", "ParentId", "InheritPermissions", "InheritRows", "LimitUsers" })
        {
            await Execute(db, $"ALTER TABLE {sql.DelimitIdentifier(users.GetTableName()!, users.GetSchema())} DROP COLUMN {sql.DelimitIdentifier(column)}");
        }

        var changes = db.Model.FindEntityType(typeof(SaChange))!;
        await Execute(db, $"DROP TABLE {sql.DelimitIdentifier(changes.GetTableName()!, changes.GetSchema())}");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => SuperAdminInitializer.InitializeAsync(sp, CancellationToken.None));
        Assert.Contains("Attributes", error.Message);
        Assert.Contains("TwoFactorSecret", error.Message);

        foreach (var version in new[] { "0.2.0", "0.4.0", "0.6.0" })
        {
            await RunAsync(db, provider, SuperAdminInitializer.GenerateUpgradeScript(db, version));
            await RunAsync(db, provider, SuperAdminInitializer.GenerateUpgradeScript(db, version));
        }

        await RunAsync(db, provider, script);
        await SuperAdminInitializer.InitializeAsync(sp, CancellationToken.None);
    }

    /// <summary>Splits the script the way sqlcmd (GO) and SQL*Plus (/) do.</summary>
    private static async Task RunAsync(DbContext db, string provider, string script)
    {
        var parts = provider switch
        {
            "sqlserver" => Regex.Split(script, @"^\s*GO\s*$", RegexOptions.Multiline),
            "oracle" or "oracle19" => Regex.Split(script, @"^/\s*$", RegexOptions.Multiline),
            _ => new[] { script },
        };
        foreach (var part in parts.Select(p => p.Trim()).Where(p => p.Length > 0 && !p.Split('\n').All(l => l.TrimStart().StartsWith("--", StringComparison.Ordinal) || l.Trim().Length == 0)))
        {
            await Execute(db, part);
        }
    }

    private static async Task Execute(DbContext db, string commandText)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync();
        }

        await using DbCommand command = connection.CreateCommand();
        command.CommandText = commandText;
        await command.ExecuteNonQueryAsync();
    }
}

public sealed class SqliteProviderTests
{
    private static string NewDb() => $"Data Source={Path.Combine(Path.GetTempPath(), $"sa-prov-{Guid.NewGuid():N}.db")};Pooling=False";

    [Fact]
    public Task Full_flow() => ProviderScenario.FullFlowAsync("sqlite", NewDb());

    [Fact]
    public Task Script_flow() => ProviderScenario.ScriptFlowAsync("sqlite", NewDb());
}

public sealed class SqlServerProviderTests
{
    private static string Cs => Environment.GetEnvironmentVariable("SA_TEST_SQLSERVER")!;

    [DatabaseFact("SA_TEST_SQLSERVER")]
    public Task Full_flow() => ProviderScenario.FullFlowAsync("sqlserver", Cs);

    [DatabaseFact("SA_TEST_SQLSERVER")]
    public Task Script_flow() => ProviderScenario.ScriptFlowAsync("sqlserver", Cs);
}

public sealed class PostgresProviderTests
{
    private static string Cs => Environment.GetEnvironmentVariable("SA_TEST_POSTGRES")!;

    [DatabaseFact("SA_TEST_POSTGRES")]
    public Task Full_flow() => ProviderScenario.FullFlowAsync("postgres", Cs);

    [DatabaseFact("SA_TEST_POSTGRES")]
    public Task Script_flow() => ProviderScenario.ScriptFlowAsync("postgres", Cs);
}

#if !NO_MYSQL_ORACLE
public sealed class MySqlProviderTests
{
    private static string Cs => Environment.GetEnvironmentVariable("SA_TEST_MYSQL")!;

    [DatabaseFact("SA_TEST_MYSQL")]
    public Task Full_flow() => ProviderScenario.FullFlowAsync("mysql", Cs);

    [DatabaseFact("SA_TEST_MYSQL")]
    public Task Script_flow() => ProviderScenario.ScriptFlowAsync("mysql", Cs);
}

public sealed class OracleProviderTests
{
    private static string Cs => Environment.GetEnvironmentVariable("SA_TEST_ORACLE")!;

    [DatabaseFact("SA_TEST_ORACLE")]
    public Task Full_flow() => ProviderScenario.FullFlowAsync("oracle", Cs);

    [DatabaseFact("SA_TEST_ORACLE")]
    public Task Full_flow_with_Oracle_19_compatibility() => ProviderScenario.FullFlowAsync("oracle19", Cs);

    [DatabaseFact("SA_TEST_ORACLE")]
    public Task Script_flow() => ProviderScenario.ScriptFlowAsync("oracle", Cs);
}
#endif
