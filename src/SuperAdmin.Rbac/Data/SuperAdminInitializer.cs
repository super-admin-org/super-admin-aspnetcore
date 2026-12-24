using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authentication;
using SuperAdmin.Rbac.Caching;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Hierarchy;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.Data;

/// <summary>Creates or migrates the plugin tables, checks them and seeds the default data. Idempotent.</summary>
internal static class SuperAdminInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken ct)
    {
        var options = services.GetRequiredService<IOptions<SuperAdminOptions>>().Value;
        var log = services.GetRequiredService<ILoggerFactory>().CreateLogger("SuperAdmin.Rbac");
        await using var db = await services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync(ct);

        await EnsureSchemaAsync(db, options.Database.EffectiveMode, log, ct);

        if (options.Seed.Enabled)
        {
            await SeedAsync(db, options, services, log, ct);
        }
    }

    private static async Task EnsureSchemaAsync(SuperAdminDbContext db, DatabaseMode mode, ILogger log, CancellationToken ct)
    {
        if (!db.Database.IsRelational())
        {
            if (mode != DatabaseMode.None)
            {
                await db.Database.EnsureCreatedAsync(ct);
            }

            return;
        }

        var hasMigrations = db.Database.GetMigrations().Any();
        if (mode == DatabaseMode.Migrate || (mode == DatabaseMode.Auto && hasMigrations))
        {
            if (!hasMigrations)
            {
                throw new InvalidOperationException(
                    "SuperAdmin: Database:Mode is Migrate, but the app has no EF Core migrations for SuperAdminDbContext. " +
                    "Add them with 'dotnet ef migrations add SuperAdminInit --context SuperAdminDbContext', or use Mode Create.");
            }

            log.LogInformation("SuperAdmin: applying EF Core migrations.");
            await db.Database.MigrateAsync(ct);
        }
        else if (mode is DatabaseMode.Auto or DatabaseMode.Create)
        {
            await CreateMissingAsync(db, log, ct);
        }

        // Fail fast in every mode: a missing table would otherwise surface as an error on the first request.
        var problems = await FindSchemaProblemsAsync(db, ct);
        if (problems.MissingTables.Count > 0 || problems.MissingColumns.Count > 0)
        {
            var missing = problems.MissingTables
                .Concat(problems.MissingColumns.Select(c => $"{c.Table}.{c.Column}"))
                .ToList();
            throw new InvalidOperationException(
                $"SuperAdmin: the database is missing {string.Join(", ", missing)} (Database:Mode = {mode}). " +
                "Create the schema with the script from 'GenerateSuperAdminSqlScript()' (or 'dotnet run -- superadmin sql-script'), " +
                "apply your migrations, or set SuperAdmin:Database:Mode to Create.");
        }
    }

    /// <summary>
    /// Creates the plugin tables when none exist, and adds the tables and columns introduced by newer package versions.
    /// EnsureCreated() is not used because it does nothing when the database already contains host tables.
    /// </summary>
    private static async Task CreateMissingAsync(SuperAdminDbContext db, ILogger log, CancellationToken ct)
    {
        var creator = db.GetService<IRelationalDatabaseCreator>();
        if (!await creator.ExistsAsync(ct))
        {
            await creator.CreateAsync(ct);
        }

        var problems = await FindSchemaProblemsAsync(db, ct);
        var tableCount = DesignModel(db).GetEntityTypes().Select(e => e.GetTableName()).Distinct().Count();
        if (problems.MissingTables.Count == tableCount)
        {
            log.LogInformation("SuperAdmin: creating tables with prefix '{Prefix}'.", db.TablePrefix);
            await creator.CreateTablesAsync(ct);
            return;
        }

        var model = DesignModel(db);
        var addedTables = AddedTables
            .Select(t => model.FindEntityType(t.Entity)!)
            .Where(e => problems.MissingTables.Contains(e.GetSchemaQualifiedTableName()!))
            .ToList();
        var addable = problems.MissingColumns.Where(c => c.Property.IsNullable || c.Property.TryGetDefaultValue(out _)).ToList();
        if (addable.Count == 0 && addedTables.Count == 0)
        {
            return;
        }

        var operations = addable.Select(c => (MigrationOperation)AddColumn(c.Property))
            .Concat(addedTables.SelectMany(e => CreateTable(db, e)))
            .ToList();

        log.LogInformation("SuperAdmin: adding {Items}.", string.Join(", ",
            addable.Select(c => $"{c.Table}.{c.Column}").Concat(addedTables.Select(e => e.GetSchemaQualifiedTableName()))));
        var commands = db.GetService<IMigrationsSqlGenerator>().Generate(operations, DesignModel(db));
        await db.GetService<IMigrationCommandExecutor>().ExecuteNonQueryAsync(commands, db.GetService<IRelationalConnection>(), ct);
    }

    private sealed record MissingColumn(string Table, string? Schema, string Column, IProperty Property);

    private sealed record SchemaProblems(List<string> MissingTables, List<MissingColumn> MissingColumns);

    /// <summary>
    /// Probes every plugin table and column with raw ADO.NET commands (not through EF),
    /// so a missing table on first start does not produce EF error logs.
    /// </summary>
    private static async Task<SchemaProblems> FindSchemaProblemsAsync(SuperAdminDbContext db, CancellationToken ct)
    {
        var problems = new SchemaProblems(new List<string>(), new List<MissingColumn>());
        var sql = db.GetService<ISqlGenerationHelper>();
        var connection = db.Database.GetDbConnection();
        var opened = connection.State != System.Data.ConnectionState.Open;
        if (opened)
        {
            await connection.OpenAsync(ct);
        }

        try
        {
            foreach (var entity in DesignModel(db).GetEntityTypes())
            {
                var tableName = entity.GetTableName()!;
                var schema = entity.GetSchema();
                var table = sql.DelimitIdentifier(tableName, schema);
                if (!await ProbeAsync(connection, $"SELECT COUNT(*) FROM {table} WHERE 1 = 0", ct))
                {
                    problems.MissingTables.Add(schema is null ? tableName : $"{schema}.{tableName}");
                    continue;
                }

                var store = StoreObjectIdentifier.Table(tableName, schema);
                var columns = entity.GetProperties()
                    .Select(p => (Property: p, Column: p.GetColumnName(store)))
                    .Where(c => c.Column is not null)
                    .ToList();
                var all = string.Join(", ", columns.Select(c => sql.DelimitIdentifier(c.Column!)));
                if (await ProbeAsync(connection, $"SELECT {all} FROM {table} WHERE 1 = 0", ct))
                {
                    continue;
                }

                foreach (var (property, column) in columns)
                {
                    if (column is not null
                        && !await ProbeAsync(connection, $"SELECT {sql.DelimitIdentifier(column)} FROM {table} WHERE 1 = 0", ct))
                    {
                        problems.MissingColumns.Add(new MissingColumn(tableName, schema, column, property));
                    }
                }
            }
        }
        finally
        {
            if (opened)
            {
                await connection.CloseAsync();
            }
        }

        return problems;
    }

    private static async Task<bool> ProbeAsync(DbConnection connection, string commandText, CancellationToken ct)
    {
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = commandText;
            await command.ExecuteScalarAsync(ct);
            return true;
        }
        catch (DbException)
        {
            return false;
        }
    }

    private static IModel DesignModel(SuperAdminDbContext db) => db.GetService<IDesignTimeModel>().Model;

    /// <summary>
    /// Columns added after the first release (0.1.0). Mode Create adds them at startup;
    /// the SQL scripts add them with an existence check, so a script also upgrades an older database.
    /// </summary>
    private static readonly (Type Entity, string Property, string Version)[] AddedColumns =
    {
        (typeof(SaUser), nameof(SaUser.Attributes), "0.2.0"),
        (typeof(SaUser), nameof(SaUser.TwoFactorSecret), "0.4.0"),
        (typeof(SaUser), nameof(SaUser.TwoFactorRecoveryCodes), "0.4.0"),
        (typeof(SaUser), nameof(SaUser.TwoFactorLastStep), "0.4.0"),
        (typeof(SaUser), nameof(SaUser.ParentId), "0.6.0"),
        (typeof(SaUser), nameof(SaUser.InheritPermissions), "0.6.0"),
        (typeof(SaUser), nameof(SaUser.InheritRows), "0.6.0"),
        (typeof(SaUser), nameof(SaUser.LimitUsers), "0.6.0"),
        (typeof(SaRole), nameof(SaRole.Level), "0.6.0"),
    };

    /// <summary>Tables added after the first release. The create script has them, and the upgrade script of their version.</summary>
    private static readonly (Type Entity, string Version)[] AddedTables =
    {
        (typeof(SaChange), "0.6.0"),
    };

    /// <summary>The operations that create one table with its indexes, out of those that create the whole model.</summary>
    private static List<MigrationOperation> CreateTable(SuperAdminDbContext db, IEntityType entity)
    {
        var table = entity.GetTableName();
        return db.GetService<IMigrationsModelDiffer>()
            .GetDifferences(null, DesignModel(db).GetRelationalModel())
            .Where(o => (o is CreateTableOperation t && t.Name == table) || (o is CreateIndexOperation i && i.Table == table))
            .ToList();
    }

    private static AddColumnOperation AddColumn(IProperty property)
    {
        var entity = (IEntityType)property.DeclaringType;
        var table = entity.GetTableName()!;
        var schema = entity.GetSchema();
        return new AddColumnOperation
        {
            Table = table,
            Schema = schema,
            Name = property.GetColumnName(StoreObjectIdentifier.Table(table, schema))!,
            ClrType = property.GetValueConverter()?.ProviderClrType ?? property.ClrType,
            ColumnType = property.GetColumnType(),
            IsNullable = property.IsColumnNullable(),
            DefaultValue = property.TryGetDefaultValue(out var value) ? value : null,
            MaxLength = property.GetMaxLength(),
        };
    }

    /// <summary>
    /// SQL that creates the plugin tables for the configured provider, table prefix and schema, and adds the
    /// columns of newer package versions to tables created by an older one. Safe to run again on SQL Server,
    /// PostgreSQL, MySQL, Oracle and SQLite (on SQLite, run the commented upgrade statements yourself once).
    /// </summary>
    public static string GenerateCreateScript(SuperAdminDbContext db) => BuildScript(db, create: true, version: null);

    /// <summary>Only the guarded statements that add the tables and columns introduced in <paramref name="version"/> (for example <c>0.4.0</c>).</summary>
    public static string GenerateUpgradeScript(SuperAdminDbContext db, string version) => BuildScript(db, create: false, version);

    private static string BuildScript(SuperAdminDbContext db, bool create, string? version)
    {
        var kind = DatabaseProvider.Of(db);
        var model = DesignModel(db);
        var generator = db.GetService<IMigrationsSqlGenerator>();
        var adds = AddedColumns
            .Where(c => version is null || c.Version == version)
            .Select(c => AddColumn(model.FindEntityType(c.Entity)!.FindProperty(c.Property)!))
            .Select(op => (Op: op, Sql: string.Join("\n", generator.Generate(new MigrationOperation[] { op }, model).Select(c => c.CommandText.Trim()))))
            .ToList();
        var script = create
            ? db.Database.GenerateCreateScript().ReplaceLineEndings("\n")
            : TablesScript(db, model, AddedTables.Where(t => t.Version == version).Select(t => t.Entity));
        var sql = db.GetService<ISqlGenerationHelper>();
        var output = new StringBuilder();

        switch (kind)
        {
            case DatabaseKind.SqlServer:
                output.Append("SET ANSI_NULLS ON;\nSET QUOTED_IDENTIFIER ON;\nGO\n\n");
                output.Append(MakeSqlServerIdempotent(script));
                foreach (var (op, statement) in adds)
                {
                    var table = SqlLiteral(sql.DelimitIdentifier(op.Table, op.Schema));
                    output.Append("IF COL_LENGTH(N'").Append(table).Append("', N'").Append(SqlLiteral(op.Name)).Append("') IS NULL\nBEGIN\n")
                        .Append(statement).Append("\nEND;\nGO\n\n");
                }

                break;

            case DatabaseKind.PostgreSql:
                output.Append(AddIfNotExists(script));
                foreach (var (_, statement) in adds)
                {
                    output.Append(Regex.Replace(statement, @"^ALTER TABLE (?<t>.+?) ADD (?!COLUMN )", "ALTER TABLE ${t} ADD COLUMN IF NOT EXISTS ")).Append("\n\n");
                }

                break;

            case DatabaseKind.Sqlite:
                output.Append(AddIfNotExists(script));
                if (adds.Count > 0)
                {
                    output.Append("-- SQLite has no ADD COLUMN IF NOT EXISTS. Upgrading a database created by an older version?\n")
                        .Append("-- Run the statements for the missing columns once (or use SuperAdmin:Database:Mode = Create):\n");
                    foreach (var (_, statement) in adds)
                    {
                        output.Append("-- ").Append(statement).Append('\n');
                    }
                }

                break;

            case DatabaseKind.MySql:
                output.Append(MakeMySqlIdempotent(script));
                foreach (var (op, statement) in adds)
                {
                    output.Append(MySqlGuard(
                        $"SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = {MySqlSchema(op.Schema)} " +
                        $"AND TABLE_NAME = '{SqlLiteral(op.Table)}' AND COLUMN_NAME = '{SqlLiteral(op.Name)}'",
                        statement));
                }

                break;

            case DatabaseKind.Oracle:
                foreach (var statement in Regex.Split(script, @"/[ \t]*(?:\r?\n|$)").Select(s => s.Trim()).Where(s => s.Length > 0))
                {
                    output.Append(OracleGuard(statement));
                }

                foreach (var (_, statement) in adds)
                {
                    output.Append(OracleGuard(statement));
                }

                break;

            default:
                output.Append("-- Not idempotent for this provider: run it once on a schema without the plugin tables.\n").Append(script);
                if (adds.Count > 0)
                {
                    output.Append("\n-- Upgrading a database created by an older version? Run the statements for the missing columns once:\n");
                    foreach (var (_, statement) in adds)
                    {
                        output.Append("-- ").Append(statement).Append('\n');
                    }
                }

                break;
        }

        return output.ToString();
    }

    /// <summary>The statements that create these tables, in the form of <c>GenerateCreateScript()</c>.</summary>
    private static string TablesScript(SuperAdminDbContext db, IModel model, IEnumerable<Type> entities)
    {
        var sql = db.GetService<ISqlGenerationHelper>();
        var script = new StringBuilder();
        foreach (var command in db.GetService<IMigrationsSqlGenerator>().Generate(
            entities.SelectMany(e => CreateTable(db, model.FindEntityType(e)!)).ToList(), model, MigrationsSqlGenerationOptions.Script))
        {
            script.Append(command.CommandText).Append(sql.BatchTerminator);
        }

        return script.ToString().ReplaceLineEndings("\n");
    }

    private static string SqlLiteral(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static string AddIfNotExists(string script)
    {
        script = Regex.Replace(script, @"^CREATE TABLE (?!IF NOT EXISTS)", "CREATE TABLE IF NOT EXISTS ", RegexOptions.Multiline);
        return Regex.Replace(script, @"^CREATE (UNIQUE )?INDEX (?!IF NOT EXISTS)", "CREATE $1INDEX IF NOT EXISTS ", RegexOptions.Multiline);
    }

    private static string MakeSqlServerIdempotent(string script)
    {
        var batches = Regex.Split(script, @"^\s*GO\s*$", RegexOptions.Multiline)
            .Select(b => b.Trim())
            .Where(b => b.Length > 0);
        var output = new StringBuilder();
        foreach (var batch in batches)
        {
            var table = Regex.Match(batch, @"^CREATE TABLE (?<name>(\[[^\]]+\]\.)?\[[^\]]+\])");
            var index = Regex.Match(batch, @"^CREATE (UNIQUE )?INDEX \[(?<index>[^\]]+)\] ON (?<table>(\[[^\]]+\]\.)?\[[^\]]+\])");
            if (table.Success)
            {
                var name = SqlLiteral(table.Groups["name"].Value);
                output.Append("IF OBJECT_ID(N'").Append(name).Append("', N'U') IS NULL\nBEGIN\n").Append(batch).Append("\nEND;\n");
            }
            else if (index.Success)
            {
                var indexName = SqlLiteral(index.Groups["index"].Value);
                var tableName = SqlLiteral(index.Groups["table"].Value);
                output.Append("IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'").Append(indexName)
                    .Append("' AND object_id = OBJECT_ID(N'").Append(tableName).Append("'))\nBEGIN\n").Append(batch).Append("\nEND;\n");
            }
            else
            {
                output.Append(batch).Append('\n');
            }

            output.Append("GO\n\n");
        }

        return output.ToString();
    }

    /// <summary>MySQL has CREATE TABLE IF NOT EXISTS, but no IF NOT EXISTS for indexes and columns.</summary>
    private static string MakeMySqlIdempotent(string script)
    {
        script = Regex.Replace(script, @"^CREATE TABLE (?!IF NOT EXISTS)", "CREATE TABLE IF NOT EXISTS ", RegexOptions.Multiline);
        return Regex.Replace(
            script,
            @"^(?<statement>CREATE (UNIQUE )?INDEX `(?<index>[^`]+)` ON (`(?<schema>[^`]+)`\.)?`(?<table>[^`]+)`[^;]*);[ \t]*\r?$",
            m => MySqlGuard(
                $"SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = " +
                $"{MySqlSchema(m.Groups["schema"].Success ? m.Groups["schema"].Value : null)} " +
                $"AND TABLE_NAME = '{SqlLiteral(m.Groups["table"].Value)}' AND INDEX_NAME = '{SqlLiteral(m.Groups["index"].Value)}'",
                m.Groups["statement"].Value).TrimEnd(),
            RegexOptions.Multiline);
    }

    private static string MySqlSchema(string? schema) => schema is null ? "DATABASE()" : $"'{SqlLiteral(schema)}'";

    /// <summary>Runs <paramref name="statement"/> only when <paramref name="countQuery"/> returns 0.</summary>
    private static string MySqlGuard(string countQuery, string statement)
    {
        var literal = SqlLiteral(statement.TrimEnd().TrimEnd(';')).Replace("\\", "\\\\", StringComparison.Ordinal);
        return $"SET @sa_sql = IF(({countQuery}) = 0, '{literal}', 'DO 0');\n" +
               "PREPARE sa_stmt FROM @sa_sql;\nEXECUTE sa_stmt;\nDEALLOCATE PREPARE sa_stmt;\n\n";
    }

    /// <summary>
    /// One PL/SQL block per statement that ignores "already exists" errors:
    /// ORA-00955 (name already used), ORA-01408 (column list already indexed), ORA-01430 (column already exists).
    /// </summary>
    private static string OracleGuard(string statement)
    {
        var wrapped = Regex.Match(statement, @"^BEGIN\s+EXECUTE IMMEDIATE '(?<sql>.*)';\s*END;$", RegexOptions.Singleline);
        var inner = wrapped.Success ? wrapped.Groups["sql"].Value : SqlLiteral(statement.TrimEnd().TrimEnd(';'));
        return "BEGIN\n  EXECUTE IMMEDIATE '" + inner + "';\n" +
               "EXCEPTION\n  WHEN OTHERS THEN\n    IF SQLCODE NOT IN (-955, -1408, -1430) THEN RAISE; END IF;\nEND;\n/\n\n";
    }

    private static async Task SeedAsync(
        SuperAdminDbContext db, SuperAdminOptions options, IServiceProvider services, ILogger log, CancellationToken ct)
    {
        var paths = new SuperAdminPaths(options);
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var withManagement = options.UI.EffectivePages.HasFlag(SuperAdminPages.Management);

        if (!await db.Settings.AnyAsync(s => s.Key == RbacCache.VersionKey, ct))
        {
            db.Settings.Add(new SaSetting { Key = RbacCache.VersionKey, Value = Stamp.New(), UpdatedAt = now });
        }

        var adminRole = await EnsureAdminRoleAsync(db, now, ct);

        foreach (var def in SystemPermissions(paths))
        {
            if (await db.Permissions.AnyAsync(p => p.Slug == def.Slug, ct))
            {
                continue;
            }

            var permission = new SaPermission
            {
                Name = def.Name,
                Slug = def.Slug,
                GroupName = def.Group,
                Description = def.Description,
                IsSystem = true,
                CreatedAt = now,
                UpdatedAt = now,
            };
            var order = 0;
            foreach (var pattern in def.Patterns)
            {
                permission.Routes.Add(new SaPermissionRoute { HttpMethods = def.Methods, PathPattern = pattern, SortOrder = order++ });
            }

            db.Permissions.Add(permission);
        }

        await db.SaveChangesAsync(ct);

        var wildcard = await db.Permissions.FirstAsync(p => p.Slug == SuperAdminDefaults.WildcardPermission, ct);
        if (!await db.RolePermissions.AnyAsync(x => x.RoleId == adminRole.Id && x.PermissionId == wildcard.Id, ct))
        {
            db.RolePermissions.Add(new SaRolePermission { RoleId = adminRole.Id, PermissionId = wildcard.Id });
        }

        await PlaceUsersAsync(db, options, now, ct);

        if (!await db.Users.AnyAsync(ct))
        {
            await SeedFirstAdminAsync(db, options, services, adminRole, paths, now, log);
        }

        if (!await db.Menus.AnyAsync(ct))
        {
            var dashboard = new SaMenu { Title = "Dashboard", Icon = "icon-chart-bar", Url = paths.Dashboard, SortOrder = 1, CreatedAt = now, UpdatedAt = now };
            db.Menus.Add(dashboard);
            if (withManagement)
            {
                var adminGroup = new SaMenu { Title = "Admin", Icon = "icon-server", Url = null, SortOrder = 100, CreatedAt = now, UpdatedAt = now };
                adminGroup.Children.AddRange(PanelPages(paths).Select((page, i) =>
                {
                    var item = new SaMenu { Title = page.Title, Icon = page.Icon, Url = page.Url, SortOrder = i + 1, CreatedAt = now, UpdatedAt = now };
                    if (IsForSuperAdmins(page.Url, paths))
                    {
                        item.Roles.Add(new SaRoleMenu { Role = adminRole });
                    }

                    return item;
                }));
                db.Menus.Add(adminGroup);
            }
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Once per database: the user hierarchy starts on in a new database. In one of an older version it stays as configured,
    /// and the users that are there go below the top user.
    /// </summary>
    private static async Task PlaceUsersAsync(SuperAdminDbContext db, SuperAdminOptions options, DateTime now, CancellationToken ct)
    {
        const string marker = "hierarchy.placed";
        if (await db.Settings.AnyAsync(s => s.Key == marker, ct))
        {
            return;
        }

        var users = await db.Users.AsNoTracking().OrderBy(u => u.Id)
            .Select(u => new { u.Id, IsSuperAdmin = u.Roles.Any(r => r.Role!.IsSuperAdmin) })
            .ToListAsync(ct);
        if (users.Count == 0)
        {
            if (!await db.Settings.AnyAsync(s => s.Key == HierarchySettings.EnabledKey, ct))
            {
                db.Settings.Add(new SaSetting { Key = HierarchySettings.EnabledKey, Value = "on", UpdatedAt = now });
            }
        }
        else
        {
            var top = (users.FirstOrDefault(u => u.Id == options.Hierarchy.TopUserId) ?? users.FirstOrDefault(u => u.IsSuperAdmin) ?? users[0]).Id;
            foreach (var user in await db.Users.Where(u => u.ParentId == null && u.Id != top).ToListAsync(ct))
            {
                user.ParentId = top;
            }
        }

        db.Settings.Add(new SaSetting { Key = marker, Value = "1", UpdatedAt = now });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Never writes a password to ILogger: log files and aggregators keep it forever.
    /// A generated password is printed to the console in Development only.
    /// </summary>
    private static Task SeedFirstAdminAsync(
        SuperAdminDbContext db, SuperAdminOptions options, IServiceProvider services, SaRole adminRole, SuperAdminPaths paths, DateTime now, ILogger log)
    {
        var userName = AdminUserName(options);
        var configured = options.Seed.AdminPassword;
        var generated = string.IsNullOrEmpty(configured);
        var isDevelopment = services.GetService<IHostEnvironment>()?.IsDevelopment() == true;

        if (generated && !isDevelopment)
        {
            log.LogWarning(
                "SuperAdmin: no admin user exists and SuperAdmin:Seed:AdminPassword is not set, so none was created. " +
                "Set the password (user-secrets, environment variable or vault) and restart, or run '<your app> superadmin seed-admin'.");
            return Task.CompletedTask;
        }

        var password = generated ? GeneratePassword() : configured!;
        var hasher = services.GetRequiredService<IPasswordHasher<SaUser>>();
        AddAdminUser(db, hasher, adminRole, userName, password, generated || options.Seed.ForcePasswordChange, now);

        if (generated)
        {
            // Console only (not ILogger), Development only.
            Console.WriteLine();
            Console.WriteLine($"SuperAdmin: created admin user '{userName}' with password: {password}");
            Console.WriteLine($"SuperAdmin: sign in at {paths.Login} and change it. This is shown once and is not logged.");
            Console.WriteLine();
            log.LogWarning("SuperAdmin: created admin user '{UserName}' with a generated password. It was printed to the console, not to the log.", userName);
        }
        else
        {
            log.LogInformation("SuperAdmin: created admin user '{UserName}' from configuration.", userName);
        }

        return Task.CompletedTask;
    }

    /// <summary>Creates the admin user for the <c>superadmin seed-admin</c> command.</summary>
    public static async Task SeedAdminCommandAsync(IServiceProvider services, string userName, string password, CancellationToken ct)
    {
        var options = services.GetRequiredService<IOptions<SuperAdminOptions>>().Value;
        PasswordPolicy.Validate(password, options.Auth);
        await using var db = await services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync(ct);

        var normalized = SaUser.Normalize(userName);
        if (await db.Users.AnyAsync(u => u.NormalizedUserName == normalized, ct))
        {
            throw new InvalidOperationException($"A user named '{userName}' already exists.");
        }

        var now = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var adminRole = await EnsureAdminRoleAsync(db, now, ct);
        var top = (await UserTree.LoadAsync(db, ct)).Root((await services.GetRequiredService<IPanelSettings>().GetAsync(ct)).Hierarchy.TopUserId);
        AddAdminUser(db, services.GetRequiredService<IPasswordHasher<SaUser>>(), adminRole, userName, password, options.Seed.ForcePasswordChange, now, top);
        await db.SaveChangesAsync(ct);
        await services.GetRequiredService<IRbacCache>().InvalidateAsync(ct);
    }

    private static async Task<SaRole> EnsureAdminRoleAsync(SuperAdminDbContext db, DateTime now, CancellationToken ct)
    {
        var adminRole = await db.Roles.FirstOrDefaultAsync(r => r.Slug == SuperAdminDefaults.AdministratorRoleSlug, ct);
        if (adminRole is null)
        {
            adminRole = new SaRole
            {
                Name = "Administrator",
                Slug = SuperAdminDefaults.AdministratorRoleSlug,
                Description = "Full access to everything.",
                IsSuperAdmin = true,
                IsSystem = true,
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.Roles.Add(adminRole);
        }

        return adminRole;
    }

    private static void AddAdminUser(
        SuperAdminDbContext db, IPasswordHasher<SaUser> hasher, SaRole adminRole, string userName, string password, bool mustChange, DateTime now, int? parentId = null)
    {
        var admin = new SaUser
        {
            UserName = userName,
            NormalizedUserName = SaUser.Normalize(userName),
            DisplayName = "Administrator",
            MustChangePassword = mustChange,
            ParentId = parentId,
            CreatedAt = now,
            UpdatedAt = now,
        };
        admin.PasswordHash = hasher.HashPassword(admin, password);
        admin.Roles.Add(new SaUserRole { Role = adminRole });
        db.Users.Add(admin);
    }

    internal static string AdminUserName(SuperAdminOptions options) =>
        string.IsNullOrWhiteSpace(options.Seed.AdminUserName) ? "admin" : options.Seed.AdminUserName.Trim();

    /// <summary>The pages of the seeded menu group "Admin".</summary>
    internal static IReadOnlyList<(string Title, string Icon, string Url)> PanelPages(SuperAdminPaths p) => new[]
    {
        ("Users", "icon-users", p.Base + "/auth/users"),
        ("Roles", "icon-user-shield", p.Base + "/auth/roles"),
        ("Permissions", "icon-ban", p.Base + "/auth/permissions"),
        ("Menu", "icon-bars", p.Base + "/auth/menu"),
        ("Routes", "icon-route", p.Base + "/auth/routes"),
        ("Operation log", "icon-history", p.Logs),
        ("Change history", "icon-undo", p.History),
        ("Templates", "icon-palette", p.Templates),
        ("Panel settings", "icon-cog", p.PanelSettings),
    };

    /// <summary>A page that only super administrators open. Its menu item shows to nobody else.</summary>
    internal static bool IsForSuperAdmins(string url, SuperAdminPaths paths) => url.Equals(paths.History, StringComparison.OrdinalIgnoreCase);

    private sealed record PermissionDef(string Slug, string Name, string Group, string Description, string Methods, string[] Patterns);

    private static IEnumerable<PermissionDef> SystemPermissions(SuperAdminPaths p)
    {
        var auth = p.Base + "/auth";
        yield return new("*", "All permissions", "System", "Grants every permission and every URL.", "", new[] { "*" });
        yield return new("dashboard", "Dashboard", "System", "Open the admin dashboard.", "GET", new[] { p.Dashboard });
        yield return new("auth.users", "Manage users", "Admin", "List, create, edit and delete users.", "", new[] { auth + "/users", auth + "/users/*" });
        yield return new("auth.roles", "Manage roles", "Admin", "List, create, edit and delete roles.", "", new[] { auth + "/roles", auth + "/roles/*" });
        yield return new("auth.permissions", "Manage permissions", "Admin", "Permissions and URL tester.", "", new[] { auth + "/permissions", auth + "/permissions/*" });
        yield return new("auth.menu", "Manage menu", "Admin", "Edit the sidebar menu.", "", new[] { auth + "/menu", auth + "/menu/*" });
        yield return new("auth.routes", "Route discovery", "Admin", "List application endpoints and their coverage.", "", new[] { auth + "/routes", auth + "/routes/*" });
        yield return new("auth.logs", "Operation log", "Admin", "View and purge the operation log.", "", new[] { auth + "/logs", auth + "/logs/*" });
        yield return new("auth.panel", "Panel settings", "Admin", "Settings of the whole panel, two-factor sign-in included.", "", new[] { p.PanelSettings, p.PanelSettings + "/*" });
        yield return new("auth.templates", "Templates", "Admin", "Pick the look of the panel for every admin.", "", new[] { p.Templates, p.Templates + "/*" });
    }

    private static string GeneratePassword() =>
        RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#$%*-_", 16);
}
