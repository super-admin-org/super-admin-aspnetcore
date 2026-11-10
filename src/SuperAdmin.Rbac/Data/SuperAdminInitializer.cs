using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Caching;
using SuperAdmin.Rbac.Domain;

namespace SuperAdmin.Rbac.Data;

/// <summary>Creates or migrates the plugin tables and seeds the default data. Idempotent.</summary>
internal static class SuperAdminInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<SuperAdminDbContext>();
        var options = sp.GetRequiredService<IOptions<SuperAdminOptions>>().Value;
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("SuperAdmin.Rbac");

        if (options.Database.AutoMigrate)
        {
            await EnsureSchemaAsync(db, log, ct);
        }

        if (options.Seed.Enabled)
        {
            await SeedAsync(db, options, sp.GetRequiredService<IPasswordHasher<SaUser>>(), log, ct);
        }
    }

    private static async Task EnsureSchemaAsync(SuperAdminDbContext db, ILogger log, CancellationToken ct)
    {
        if (!db.Database.IsRelational())
        {
            await db.Database.EnsureCreatedAsync(ct);
            return;
        }

        if (db.Database.GetMigrations().Any())
        {
            log.LogInformation("SuperAdmin: applying EF Core migrations.");
            await db.Database.MigrateAsync(ct);
            return;
        }

        // No migrations in the host: create the plugin tables directly.
        // EnsureCreated() is not used because it skips creation when the database
        // already contains other (host) tables.
        var creator = db.GetService<IRelationalDatabaseCreator>();
        if (!await creator.ExistsAsync(ct))
        {
            await creator.CreateAsync(ct);
        }

        if (!await TablesExistAsync(db, ct))
        {
            log.LogInformation("SuperAdmin: creating tables with prefix '{Prefix}'.", db.TablePrefix);
            await creator.CreateTablesAsync(ct);
        }
    }

    /// <summary>
    /// Probes the settings table with a raw ADO.NET command (not through EF), so a missing
    /// table on first start does not produce EF error logs.
    /// </summary>
    private static async Task<bool> TablesExistAsync(SuperAdminDbContext db, CancellationToken ct)
    {
        var entity = db.Model.FindEntityType(typeof(SaSetting))!;
        var sql = db.GetService<ISqlGenerationHelper>();
        var table = sql.DelimitIdentifier(entity.GetTableName()!, entity.GetSchema());

        var connection = db.Database.GetDbConnection();
        var opened = connection.State != System.Data.ConnectionState.Open;
        if (opened)
        {
            await connection.OpenAsync(ct);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {table} WHERE 1 = 0";
            await command.ExecuteScalarAsync(ct);
            return true;
        }
        catch (System.Data.Common.DbException)
        {
            return false;
        }
        finally
        {
            if (opened)
            {
                await connection.CloseAsync();
            }
        }
    }

    private static async Task SeedAsync(
        SuperAdminDbContext db, SuperAdminOptions options, IPasswordHasher<SaUser> hasher, ILogger log, CancellationToken ct)
    {
        var paths = new SuperAdminPaths(options);
        var now = DateTime.UtcNow;

        if (!await db.Settings.AnyAsync(s => s.Key == RbacCache.VersionKey, ct))
        {
            db.Settings.Add(new SaSetting { Key = RbacCache.VersionKey, Value = Stamp.New(), UpdatedAt = now });
        }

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
            };
            db.Roles.Add(adminRole);
        }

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

        if (!await db.Users.AnyAsync(ct))
        {
            var generated = string.IsNullOrEmpty(options.Seed.AdminPassword);
            var password = generated ? GeneratePassword() : options.Seed.AdminPassword!;
            var userName = string.IsNullOrWhiteSpace(options.Seed.AdminUserName) ? "admin" : options.Seed.AdminUserName.Trim();

            var admin = new SaUser
            {
                UserName = userName,
                NormalizedUserName = SaUser.Normalize(userName),
                DisplayName = "Administrator",
                MustChangePassword = generated || options.Seed.ForcePasswordChange,
            };
            admin.PasswordHash = hasher.HashPassword(admin, password);
            admin.Roles.Add(new SaUserRole { Role = adminRole });
            db.Users.Add(admin);

            if (generated)
            {
                log.LogWarning(
                    "SuperAdmin: created admin user '{UserName}' with generated password '{Password}'. " +
                    "This message is shown once. Sign in at {LoginPath} and change the password.",
                    userName, password, paths.Login);
            }
            else
            {
                log.LogInformation("SuperAdmin: created admin user '{UserName}' from configuration.", userName);
            }
        }

        if (!await db.Menus.AnyAsync(ct))
        {
            var dashboard = new SaMenu { Title = "Dashboard", Icon = "icon-chart-bar", Url = paths.Dashboard, SortOrder = 1 };
            var adminGroup = new SaMenu { Title = "Admin", Icon = "icon-server", Url = null, SortOrder = 100 };
            adminGroup.Children.AddRange(new[]
            {
                new SaMenu { Title = "Users", Icon = "icon-users", Url = paths.Base + "/auth/users", SortOrder = 1 },
                new SaMenu { Title = "Roles", Icon = "icon-user-shield", Url = paths.Base + "/auth/roles", SortOrder = 2 },
                new SaMenu { Title = "Permissions", Icon = "icon-ban", Url = paths.Base + "/auth/permissions", SortOrder = 3 },
                new SaMenu { Title = "Menu", Icon = "icon-bars", Url = paths.Base + "/auth/menu", SortOrder = 4 },
                new SaMenu { Title = "Routes", Icon = "icon-route", Url = paths.Base + "/auth/routes", SortOrder = 5 },
                new SaMenu { Title = "Operation log", Icon = "icon-history", Url = paths.Base + "/auth/logs", SortOrder = 6 },
            });
            db.Menus.AddRange(dashboard, adminGroup);
        }

        await db.SaveChangesAsync(ct);
    }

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
    }

    private static string GeneratePassword() =>
        RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#$%*-_", 16);
}
