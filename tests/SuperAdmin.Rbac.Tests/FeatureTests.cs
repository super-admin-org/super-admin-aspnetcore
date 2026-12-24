using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Blazor;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Events;
using SuperAdmin.Rbac.Management;
using SuperAdmin.Rbac.OperationLog;

namespace SuperAdmin.Rbac.Tests;

/// <summary>A standalone service provider (no web host) on its own SQLite file.</summary>
internal sealed class TestServices : IAsyncDisposable
{
    public string DbPath { get; } = Path.Combine(Path.GetTempPath(), $"sa-unit-{Guid.NewGuid():N}.db");
    public ServiceProvider Provider { get; }
    public CapturingLoggerProvider Logs { get; } = new();

    public TestServices(Action<SuperAdminOptions>? configure = null, Action<IServiceCollection>? services = null, string environment = "Development")
    {
        var collection = new ServiceCollection();
        collection.AddLogging(l => l.AddProvider(Logs));
        var host = new TestHostEnvironment { EnvironmentName = environment };
        collection.AddSingleton<IHostEnvironment>(host);
        collection.AddSingleton<Microsoft.AspNetCore.Hosting.IWebHostEnvironment>(host);
        collection.AddSuperAdmin(null, db => db.UseSqlite($"Data Source={DbPath}"), o =>
        {
            o.Seed.AdminPassword = "Admin#12345";
            o.Seed.ForcePasswordChange = false;
            o.Cache.VersionCheckSeconds = 0;
            configure?.Invoke(o);
        });
        services?.Invoke(collection);
        Provider = collection.BuildServiceProvider();
    }

    public Task InitializeAsync() => SuperAdminInitializer.InitializeAsync(Provider, CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        await Provider.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            File.Delete(DbPath);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Editor role with posts.list + posts.edit, a user "ed", and a Content > Posts menu item.</summary>
    public async Task<SaUser> SeedEditorAsync()
    {
        using var scope = Provider.CreateScope();
        var sp = scope.ServiceProvider;
        var list = await sp.GetRequiredService<PermissionAdminService>().CreateAsync(AccessSnapshot.System, new PermissionInput
        {
            Name = "List posts", Slug = "posts.list", Routes = { new RouteInput { Methods = "GET", Pattern = "/admin/posts" } },
        });
        var edit = await sp.GetRequiredService<PermissionAdminService>().CreateAsync(AccessSnapshot.System, new PermissionInput
        {
            Name = "Edit posts", Slug = "posts.edit", Routes = { new RouteInput { Methods = "GET,POST", Pattern = "/admin/posts/{id}/edit" } },
        });
        var role = await sp.GetRequiredService<RoleAdminService>().CreateAsync(AccessSnapshot.System, new RoleInput
        {
            Name = "Editor", Slug = "editor", PermissionIds = { list.Id, edit.Id },
        });
        var content = await sp.GetRequiredService<MenuAdminService>().CreateAsync(AccessSnapshot.System, new MenuInput { Title = "Content" });
        await sp.GetRequiredService<MenuAdminService>().CreateAsync(AccessSnapshot.System, new MenuInput { ParentId = content.Id, Title = "Posts", Url = "/admin/posts" });
        return await sp.GetRequiredService<UserAdminService>().CreateAsync(AccessSnapshot.System, new UserInput
        {
            UserName = "ed", DisplayName = "Ed", Password = "Editor#12345", RoleIds = { role.Id },
        });
    }

    /// <summary>The principal the SuperAdmin cookie would carry for this user.</summary>
    public async Task<ClaimsPrincipal> PrincipalAsync(string userName)
    {
        await using var db = await Provider.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync();
        var user = await db.Users.SingleAsync(u => u.UserName == userName);
        return new ClaimsPrincipal(new ClaimsIdentity(
            new[]
            {
                new Claim(SuperAdminClaims.UserId, user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new Claim(SuperAdminClaims.UserName, user.UserName),
                new Claim(SuperAdminClaims.SecurityStamp, user.SecurityStamp),
            },
            SuperAdminDefaults.Scheme));
    }
}

internal sealed class TestHostEnvironment : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
{
    public string WebRootPath { get; set; } = AppContext.BaseDirectory;
    public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    public string EnvironmentName { get; set; } = "Development";
    public string ApplicationName { get; set; } = typeof(TestHostEnvironment).Assembly.GetName().Name!;
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
    public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
}

internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    public List<string> Messages { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(this);

    public void Dispose()
    {
    }

    private sealed class Logger(CapturingLoggerProvider owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (owner.Messages)
            {
                owner.Messages.Add(formatter(state, exception));
            }
        }
    }
}

internal sealed class TestNavigationManager : NavigationManager
{
    public TestNavigationManager(string uri, string baseUri = "http://localhost/") => Initialize(baseUri, uri);

    public void Go(string uri)
    {
        Uri = ToAbsoluteUri(uri).ToString();
        NotifyLocationChanged(isInterceptedLink: false);
    }

    protected override void NavigateToCore(string uri, NavigationOptions options) => Go(uri);
}

public sealed class DbContextFactoryTests
{
    [Fact]
    public async Task Concurrent_calls_in_one_scope_do_not_share_a_DbContext()
    {
        // In a Blazor circuit every component shares one scope. With a scoped DbContext these calls throw
        // "A second operation was started on this context instance".
        await using var t = new TestServices();
        await t.InitializeAsync();
        await t.SeedEditorAsync();
        using var scope = t.Provider.CreateScope();
        var sp = scope.ServiceProvider;
        var users = sp.GetRequiredService<UserAdminService>();
        var roles = sp.GetRequiredService<RoleAdminService>();
        var permissions = sp.GetRequiredService<PermissionAdminService>();
        var queries = sp.GetRequiredService<SuperAdminQueries>();

        var calls = Enumerable.Range(0, 25).SelectMany(_ => new Task[]
        {
            users.ListAsync(null),
            roles.ListAsync(),
            permissions.ListAsync(),
            queries.GetDashboardAsync(),
        });
        await Task.WhenAll(calls);

        Assert.NotNull(sp.GetRequiredService<SuperAdminDbContext>());
    }

    [Fact]
    public async Task Dates_are_read_back_as_utc()
    {
        await using var t = new TestServices();
        await t.InitializeAsync();
        using var scope = t.Provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>();

        var user = await db.Users.AsNoTracking().FirstAsync();
        Assert.Equal(DateTimeKind.Utc, user.CreatedAt.Kind);

        await db.Users.ExecuteUpdateAsync(u => u.SetProperty(x => x.LockoutEnd, new DateTime(2030, 1, 1, 8, 0, 0, DateTimeKind.Utc)));
        var reread = await db.Users.AsNoTracking().FirstAsync();
        Assert.Equal(DateTimeKind.Utc, reread.LockoutEnd!.Value.Kind);
        Assert.Equal(8, reread.LockoutEnd.Value.Hour);
    }
}

public sealed class SchemaTests
{
    [Fact]
    public async Task Mode_None_fails_fast_when_tables_are_missing()
    {
        await using var t = new TestServices(o => o.Database.Mode = DatabaseMode.None);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(t.InitializeAsync);
        Assert.Contains("sa_users", error.Message);
        Assert.Contains("GenerateSuperAdminSqlScript", error.Message);
    }

    [Fact]
    public async Task Obsolete_AutoMigrate_false_means_Mode_None()
    {
        await using var t = new TestServices(o => o.Database.AutoMigrate = false);
        await Assert.ThrowsAsync<InvalidOperationException>(t.InitializeAsync);
    }

    [Fact]
    public async Task Sqlite_script_is_idempotent_and_satisfies_Mode_None()
    {
        await using var t = new TestServices(o => o.Database.Mode = DatabaseMode.None);
        var script = t.Provider.GenerateSuperAdminSqlScript();
        Assert.Contains("CREATE TABLE IF NOT EXISTS \"sa_users\"", script);

        await using (var db = await t.Provider.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync())
        {
            await db.Database.ExecuteSqlRawAsync(script);
            await db.Database.ExecuteSqlRawAsync(script);
        }

        await t.InitializeAsync();
        using var scope = t.Provider.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>().Users.AnyAsync());
    }

    [Fact]
    public async Task Sql_server_script_wraps_every_statement_in_an_existence_check()
    {
        var script = SqlServerScript("app");
        Assert.Contains("IF OBJECT_ID(N'[app].[sa_users]', N'U') IS NULL", script);
        Assert.Contains("IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_users_NormalizedUserName'", script);
        var creates = System.Text.RegularExpressions.Regex.Matches(script, @"^CREATE ", System.Text.RegularExpressions.RegexOptions.Multiline).Count;
        var columnGuards = System.Text.RegularExpressions.Regex.Matches(script, @"^IF COL_LENGTH", System.Text.RegularExpressions.RegexOptions.Multiline).Count;
        Assert.Equal(creates + columnGuards, System.Text.RegularExpressions.Regex.Matches(script, @"^BEGIN$", System.Text.RegularExpressions.RegexOptions.Multiline).Count);
    }

    [Fact]
    public void Sql_server_script_sets_session_options_and_adds_new_columns_with_a_guard()
    {
        var script = SqlServerScript(null);
        Assert.StartsWith("SET ANSI_NULLS ON;\nSET QUOTED_IDENTIFIER ON;\nGO\n", script);
        Assert.Contains("IF COL_LENGTH(N'[sa_users]', N'Attributes') IS NULL\nBEGIN\nALTER TABLE [sa_users] ADD [Attributes] nvarchar(max) NULL;\nEND;", script);
    }

#if !NO_MYSQL_ORACLE
    [Fact]
    public void Oracle_model_and_script_handle_empty_strings_long_text_and_reruns()
    {
        using var db = Context("oracle");
        var model = db.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model;
        Assert.True(model.FindEntityType(typeof(SaPermissionRoute))!.FindProperty(nameof(SaPermissionRoute.HttpMethods))!.IsNullable);
        Assert.Equal("NCLOB", model.FindEntityType(typeof(SaUser))!.FindProperty(nameof(SaUser.Attributes))!.GetColumnType());

        var script = SuperAdminInitializer.GenerateCreateScript(db);
        var blocks = System.Text.RegularExpressions.Regex.Matches(script, @"^/$", System.Text.RegularExpressions.RegexOptions.Multiline).Count;
        Assert.Equal(blocks, System.Text.RegularExpressions.Regex.Matches(script, @"IF SQLCODE NOT IN \(-955, -1408, -1430\)").Count);
        Assert.Contains("EXECUTE IMMEDIATE 'ALTER TABLE \"sa_users\" ADD \"Attributes\" NCLOB';", script);
    }

    [Fact]
    public void MySql_script_guards_indexes_and_new_columns()
    {
        using var db = Context("mysql");
        var script = SuperAdminInitializer.GenerateCreateScript(db);
        Assert.DoesNotMatch(@"(?m)^CREATE (UNIQUE )?INDEX", script);
        Assert.Contains("INDEX_NAME = 'IX_sa_users_NormalizedUserName'", script);
        Assert.Contains("COLUMN_NAME = 'Attributes'", script);
        Assert.DoesNotMatch(@"(?m)^CREATE TABLE `", script);
    }

    /// <summary>
    /// The package ships sql/{provider}/0001_init.sql and 0002_user_attributes.sql (default prefix and schema).
    /// Regenerate them with: set SA_UPDATE_SQL=1 and run the tests.
    /// </summary>
#endif

    [Theory]
    [InlineData("sqlserver", "SQL Server")]
    [InlineData("postgresql", "PostgreSQL")]
#if !NO_MYSQL_ORACLE
    [InlineData("mysql", "MySQL")]
    [InlineData("oracle", "Oracle")]
#endif
    [InlineData("sqlite", "SQLite")]
    public void Shipped_sql_scripts_are_up_to_date(string provider, string name)
    {
        using var db = Context(provider);
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "SuperAdmin.Rbac.slnx")))
        {
            root = Path.GetDirectoryName(root)!;
        }

        var run = provider switch
        {
            "sqlserver" => "sqlcmd -i <file> (or SSMS)",
            "postgresql" => "psql -f <file>",
            "mysql" => "mysql <database> < <file>",
            "oracle" => "SQL*Plus / SQLcl @<file> (or SQL Developer, Run Script)",
            _ => "sqlite3 <database> < <file>",
        };
        var files = new Dictionary<string, string>
        {
            ["0001_init.sql"] =
                $"-- SuperAdmin.Rbac schema for {name} (table prefix sa_, default schema). Safe to run again.\n" +
                "-- Also adds columns of newer versions to tables created by an older version.\n" +
                $"-- Run: {run}\n" +
                "-- For another prefix or schema use: dotnet run -- superadmin sql-script --output init.sql\n\n" +
                SuperAdminInitializer.GenerateCreateScript(db),
            ["0002_user_attributes.sql"] =
                $"-- SuperAdmin.Rbac 0.2.0 upgrade for {name}: adds sa_users.Attributes to a database created by 0.1.x.\n" +
                "-- Safe to run again. Not needed after 0001_init.sql from 0.2.0 or later.\n" +
                $"-- Run: {run}\n\n" +
                SuperAdminInitializer.GenerateUpgradeScript(db, "0.2.0"),
            ["0003_two_factor.sql"] =
                $"-- SuperAdmin.Rbac 0.4.0 upgrade for {name}: adds the two-factor columns of sa_users to a database created by 0.3.x or older.\n" +
                "-- Safe to run again. Not needed after 0001_init.sql from 0.4.0 or later.\n" +
                $"-- Run: {run}\n\n" +
                SuperAdminInitializer.GenerateUpgradeScript(db, "0.4.0"),
            ["0004_hierarchy_and_history.sql"] =
                $"-- SuperAdmin.Rbac 0.6.0 upgrade for {name}: adds the user hierarchy and the change history to a database created by 0.5.x or older.\n" +
                "-- Safe to run again. Not needed after 0001_init.sql from 0.6.0 or later.\n" +
                $"-- Run: {run}\n\n" +
                SuperAdminInitializer.GenerateUpgradeScript(db, "0.6.0"),
        };

        foreach (var (file, expected) in files)
        {
            var path = Path.Combine(root, "src", "SuperAdmin.Rbac", "sql", provider, file);
            if (Environment.GetEnvironmentVariable("SA_UPDATE_SQL") == "1")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, expected);
            }

            Assert.Equal(expected, File.ReadAllText(path).ReplaceLineEndings("\n"));
        }
    }

    private static SuperAdminDbContext Context(string provider)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSuperAdmin(null, db =>
        {
            switch (provider)
            {
                case "sqlserver": db.UseSqlServer("Server=unused"); break;
                case "postgresql": db.UseNpgsql("Host=unused"); break;
#if !NO_MYSQL_ORACLE
                case "mysql": db.UseMySQL("Server=unused"); break;
                case "oracle": db.UseOracle("Data Source=unused"); break;
#endif
                default: db.UseSqlite("Data Source=unused"); break;
            }
        });
        var sp = services.BuildServiceProvider();
        return sp.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContext();
    }

    [Fact]
    public async Task Mode_Create_adds_a_column_added_by_a_newer_package_version()
    {
        await using var t = new TestServices();
        await t.InitializeAsync();
        await using (var db = await t.Provider.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync())
        {
            // A database created by 0.1.x has no Attributes column.
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"sa_users\" DROP COLUMN \"Attributes\"");
        }

        await t.InitializeAsync();

        using var scope = t.Provider.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserAdminService>().CreateAsync(AccessSnapshot.System, new UserInput
        {
            UserName = "attr", DisplayName = "Attr", Password = "Attr#12345", Attributes = new() { ["mobile"] = "+8801700000000" },
        });
        Assert.Equal("+8801700000000", (await scope.ServiceProvider.GetRequiredService<IAccessService>().GetSnapshotAsync(user.Id))!.Attributes["mobile"]);
    }

    private static string SqlServerScript(string? schema)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSuperAdmin(null, db => db.UseSqlServer("Server=localhost;Database=unused;Trusted_Connection=True"), o => o.Database.Schema = schema);
        using var provider = services.BuildServiceProvider();
        return provider.GenerateSuperAdminSqlScript();
    }
}

/// <summary>These tests replace Console.Out and an environment variable, so they must not run in parallel with others.</summary>
[CollectionDefinition("Console", DisableParallelization = true)]
public sealed class ConsoleCollection
{
}

[Collection("Console")]
public sealed class SeedPasswordTests
{
    [Fact]
    public async Task Generated_password_goes_to_the_console_in_Development_and_never_to_the_log()
    {
        await using var t = new TestServices(o => o.Seed.AdminPassword = null);
        var console = new StringWriter();
        var original = Console.Out;
        Console.SetOut(console);
        try
        {
            await t.InitializeAsync();
        }
        finally
        {
            Console.SetOut(original);
        }

        var password = System.Text.RegularExpressions.Regex.Match(console.ToString(), "with password: (\\S+)").Groups[1].Value;
        Assert.NotEmpty(password);
        Assert.DoesNotContain(t.Logs.Messages, m => m.Contains(password, StringComparison.Ordinal));

        using var scope = t.Provider.CreateScope();
        var admin = await scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>().Users.SingleAsync();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<SaUser>>();
        Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(admin, admin.PasswordHash, password));
    }

    [Fact]
    public async Task Production_without_a_password_creates_no_admin()
    {
        await using var t = new TestServices(o => o.Seed.AdminPassword = null, environment: "Production");
        await t.InitializeAsync();

        using var scope = t.Provider.CreateScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>().Users.AnyAsync());
        Assert.Contains(t.Logs.Messages, m => m.Contains("seed-admin", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Seed_admin_command_creates_the_user_from_the_environment_variable()
    {
        await using var t = new TestServices(o => o.Seed.AdminPassword = null, environment: "Production");
        Environment.SetEnvironmentVariable("SUPERADMIN_ADMIN_PASSWORD", "Ops#123456");
        try
        {
            Assert.True(await SuperAdminCommands.RunAsync(t.Provider, new[] { "superadmin", "seed-admin", "--user", "ops" }, CancellationToken.None));
        }
        finally
        {
            Environment.SetEnvironmentVariable("SUPERADMIN_ADMIN_PASSWORD", null);
        }

        using var scope = t.Provider.CreateScope();
        var ops = await scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>().Users.Include(u => u.Roles).ThenInclude(r => r.Role).SingleAsync();
        Assert.Equal("ops", ops.UserName);
        Assert.True(ops.Roles.Single().Role!.IsSuperAdmin);
        Assert.DoesNotContain(t.Logs.Messages, m => m.Contains("Ops#123456", StringComparison.Ordinal));
        Assert.False(await SuperAdminCommands.RunAsync(t.Provider, new[] { "--urls", "http://x" }, CancellationToken.None));
    }
}

public sealed class ImportTests
{
    [Fact]
    public async Task User_can_be_imported_with_an_existing_hash_id_lockout_and_attributes()
    {
        await using var t = new TestServices();
        await t.InitializeAsync();
        using var scope = t.Provider.CreateScope();
        var sp = scope.ServiceProvider;
        var users = sp.GetRequiredService<UserAdminService>();

        // A hash made by another app with the same ASP.NET Core Identity PasswordHasher (v3).
        var hash = new PasswordHasher<object>().HashPassword(new object(), "Legacy#12345");
        var lockout = new DateTime(2031, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        var imported = await users.CreateAsync(AccessSnapshot.System, new UserInput
        {
            Id = 500,
            UserName = "legacy",
            DisplayName = "Legacy",
            PasswordHash = hash,
            LockoutEnd = lockout,
            MustChangePassword = true,
            Attributes = new() { ["employeeId"] = "E-42" },
        });

        Assert.Equal(500, imported.Id);
        var stored = await users.GetAsync(500);
        Assert.Equal(hash, stored!.PasswordHash);
        Assert.Equal(lockout, stored.LockoutEnd);
        Assert.True(stored.MustChangePassword);
        Assert.Equal("E-42", stored.GetAttributes()["employeeId"]);
        var hasher = sp.GetRequiredService<IPasswordHasher<SaUser>>();
        Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(stored, stored.PasswordHash, "Legacy#12345"));

        var next = await users.CreateAsync(AccessSnapshot.System, new UserInput { UserName = "after", DisplayName = "After", Password = "After#12345" });
        Assert.True(next.Id > 500);

        await Assert.ThrowsAsync<SuperAdminValidationException>(() => users.CreateAsync(AccessSnapshot.System, new UserInput
        {
            Id = 500, UserName = "dup", DisplayName = "Dup", Password = "Dup#123456",
        }));
        await Assert.ThrowsAsync<SuperAdminValidationException>(() => users.CreateAsync(AccessSnapshot.System, new UserInput
        {
            UserName = "both", DisplayName = "Both", Password = "Both#12345", PasswordHash = hash,
        }));
        await Assert.ThrowsAsync<SuperAdminValidationException>(() => users.CreateAsync(AccessSnapshot.System, new UserInput
        {
            UserName = "bad", DisplayName = "Bad", PasswordHash = "not-a-hash",
        }));
    }
}

public sealed class UrlPolicyTests
{
    [Fact]
    public async Task Url_policy_checks_paths_url_resources_and_the_Blazor_location()
    {
        var navigation = new TestNavigationManager("http://localhost/admin/posts");
        await using var t = new TestServices(services: s => s.AddScoped<NavigationManager>(_ => navigation));
        await t.InitializeAsync();
        await t.SeedEditorAsync();
        var editor = await t.PrincipalAsync("ed");

        using var scope = t.Provider.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        async Task<bool> Can(object? resource) => (await authorization.AuthorizeAsync(editor, resource, SuperAdminDefaults.UrlPolicy)).Succeeded;

        Assert.True(await Can("/admin/posts"));
        Assert.False(await Can("/admin/auth/users"));
        Assert.True(await Can(new UrlResource("POST", "/admin/posts/7/edit")));
        Assert.False(await Can(new UrlResource("POST", "/admin/posts/7/delete")));

        // AuthorizeRouteView passes RouteData; the handler reads the current location from NavigationManager.
        var routeData = new RouteData(typeof(SaCan), new Dictionary<string, object?>());
        Assert.True(await Can(routeData));
        navigation.Go("/admin/auth/roles?x=1");
        Assert.False(await Can(routeData));

        var anonymous = new ClaimsPrincipal(new ClaimsIdentity());
        Assert.False((await authorization.AuthorizeAsync(anonymous, "/admin/posts", SuperAdminDefaults.UrlPolicy)).Succeeded);
    }

    [Fact]
    public void HasUrlPermission_attribute_uses_the_policy_and_no_scheme()
    {
        // Blazor throws NotSupportedException for [Authorize] data with AuthenticationSchemes.
        var attribute = new HasUrlPermissionAttribute();
        Assert.Equal(SuperAdminDefaults.UrlPolicy, attribute.Policy);
        Assert.Null(attribute.AuthenticationSchemes);
    }
}

public sealed class BlazorTests
{
    private static async Task<(TestServices Services, ClaimsPrincipal Editor, SaUser User)> SetupAsync()
    {
        var t = new TestServices(
            o => o.Auth.RevalidationMinutes = 1,
            s =>
            {
                s.AddSuperAdminBlazor();
                s.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
                s.AddScoped<NavigationManager>(_ => new TestNavigationManager("http://localhost/admin/posts"));
            });
        await t.InitializeAsync();
        var user = await t.SeedEditorAsync();
        return (t, await t.PrincipalAsync("ed"), user);
    }

    private static void SetState(IServiceProvider scope, ClaimsPrincipal user) =>
        ((IHostEnvironmentAuthenticationStateProvider)scope.GetRequiredService<AuthenticationStateProvider>())
            .SetAuthenticationState(Task.FromResult(new AuthenticationState(user)));

    [Fact]
    public async Task Revalidation_ends_the_circuit_after_force_logout_or_deactivation()
    {
        var (t, editor, user) = await SetupAsync();
        await using var _ = t;
        using var scope = t.Provider.CreateScope();
        var provider = scope.ServiceProvider.GetRequiredService<SuperAdminAuthenticationStateProvider>();
        Assert.Same(provider, scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>());
        SetState(scope.ServiceProvider, editor);

        var validate = typeof(SuperAdminAuthenticationStateProvider).GetMethod("ValidateAuthenticationStateAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        Task<bool> Validate() => (Task<bool>)validate.Invoke(provider, new object[] { new AuthenticationState(editor), CancellationToken.None })!;

        Assert.True(await Validate());
        var current = scope.ServiceProvider.GetRequiredService<ICurrentAdmin>();
        Assert.True(await current.CanAsync("posts.edit"));

        using (var admin = t.Provider.CreateScope())
        {
            await admin.ServiceProvider.GetRequiredService<UserAdminService>().ForceLogoutAsync(AccessSnapshot.System, user.Id);
        }

        Assert.False(await Validate());

        // Same circuit scope: ICurrentAdmin must not keep the old snapshot.
        Assert.Null(await current.GetAsync());
    }

    [Fact]
    public async Task SaCan_and_SuperAdminMenu_render_only_what_the_user_may_see()
    {
        var (t, editor, _) = await SetupAsync();
        await using var _ = t;
        using var scope = t.Provider.CreateScope();
        SetState(scope.ServiceProvider, editor);

        await using var renderer = new HtmlRenderer(scope.ServiceProvider, t.Provider.GetRequiredService<ILoggerFactory>());
        async Task<string> Render<T>(Dictionary<string, object?> parameters) where T : IComponent =>
            await renderer.Dispatcher.InvokeAsync(async () =>
                (await renderer.RenderComponentAsync<T>(ParameterView.FromDictionary(parameters))).ToHtmlString());

        RenderFragment Text(string text) => b => b.AddContent(0, text);

        Assert.Contains("CAN-EDIT", await Render<SaCan>(new() { ["Permission"] = "posts.edit", ["ChildContent"] = Text("CAN-EDIT") }));
        Assert.DoesNotContain("CAN-DELETE", await Render<SaCan>(new() { ["Permission"] = "posts.delete", ["ChildContent"] = Text("CAN-DELETE") }));
        Assert.Contains("NO-DELETE", await Render<SaCan>(new()
        {
            ["Permission"] = "posts.delete", ["ChildContent"] = Text("CAN-DELETE"), ["Denied"] = Text("NO-DELETE"),
        }));
        Assert.Contains("ROLE-OK", await Render<SaCan>(new() { ["Roles"] = "editor, author", ["ChildContent"] = Text("ROLE-OK") }));
        Assert.DoesNotContain("URL-OK", await Render<SaCan>(new() { ["Url"] = "/admin/auth/users", ["ChildContent"] = Text("URL-OK") }));

        var menu = await Render<SuperAdminMenu>(new());
        Assert.Contains("Posts", menu);
        Assert.Contains("href=\"/admin/posts\"", menu);
        Assert.DoesNotContain("Users", menu);
    }
}

public sealed class DefaultSchemeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SetDefaultScheme_controls_the_default_authentication_scheme(bool setDefault)
    {
        // With a single registered scheme ASP.NET Core picks it as the default by itself, so add a host scheme.
        await using var t = new TestServices(o => o.Auth.SetDefaultScheme = setDefault, s => s.AddAuthentication().AddCookie("Host"));
        var schemes = t.Provider.GetRequiredService<IAuthenticationSchemeProvider>();
        var scheme = await schemes.GetDefaultAuthenticateSchemeAsync();
        Assert.Equal(setDefault ? SuperAdminDefaults.Scheme : null, scheme?.Name);
    }
}

public sealed class RecordingEvents : ISuperAdminEvents
{
    public List<object> Events { get; } = new();

    private Task Add(object e)
    {
        lock (Events)
        {
            Events.Add(e);
        }

        return Task.CompletedTask;
    }

    public Task SignedInAsync(SignedInEvent e, CancellationToken ct) => Add(e);
    public Task SignInFailedAsync(SignInFailedEvent e, CancellationToken ct) => Add(e);
    public Task SignedOutAsync(SignedOutEvent e, CancellationToken ct) => Add(e);
    public Task UserChangedAsync(UserChangedEvent e, CancellationToken ct) => Add(e);
    public Task RoleChangedAsync(RoleChangedEvent e, CancellationToken ct) => Add(e);
    public Task PermissionChangedAsync(PermissionChangedEvent e, CancellationToken ct) => Add(e);
    public Task PanelSettingsChangedAsync(PanelSettingsChangedEvent e, CancellationToken ct) => Add(e);
}

public sealed class RecordingSink : IOperationLogSink
{
    public List<SaOperationLog> Entries { get; } = new();

    public Task WriteAsync(IReadOnlyList<SaOperationLog> entries, CancellationToken ct)
    {
        lock (Entries)
        {
            Entries.AddRange(entries);
        }

        return Task.CompletedTask;
    }
}

public sealed class HookTests
{
    [Fact]
    public async Task Events_and_operation_log_sinks_receive_sign_ins_and_changes()
    {
        var events = new RecordingEvents();
        var sink = new RecordingSink();
        await using var app = new ConfiguredAppFactory(
            new Dictionary<string, string?> { ["SuperAdmin:OperationLog:WriteToDatabase"] = "false" },
            s =>
            {
                s.AddSingleton<ISuperAdminEvents>(events);
                s.AddSingleton<IOperationLogSink>(sink);
            });

        await SampleAppFactory.PostLoginAsync(app.Browser(), "admin", "wrong");
        var client = await app.LoginAsync("admin", "Admin#12345");
        var token = SampleAppFactory.Token(await client.GetStringAsync("/admin/auth/setting"));
        await client.PostAsync("/admin/auth/setting", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.DisplayName"] = "Administrator",
            ["__RequestVerificationToken"] = token,
        }));

        using (var scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<RoleAdminService>().CreateAsync(AccessSnapshot.System, new RoleInput { Name = "Hooked", Slug = "hooked" });
        }

        lock (events.Events)
        {
            Assert.Contains(events.Events, e => e is SignInFailedEvent { UserName: "admin", Reason: SignInFailureReason.WrongPassword });
            Assert.Contains(events.Events, e => e is SignedInEvent { UserName: "admin" });
            Assert.Contains(events.Events, e => e is RoleChangedEvent { Kind: ChangeKind.Created, Slug: "hooked", Actor.UserId: 0 });
        }

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && !HasEntry(sink))
        {
            await Task.Delay(100);
        }

        Assert.True(HasEntry(sink));
        using (var scope = app.Services.CreateScope())
        {
            Assert.False(await scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>().OperationLogs.AnyAsync());
        }
    }

    private static bool HasEntry(RecordingSink sink)
    {
        lock (sink.Entries)
        {
            return sink.Entries.Any(e => e.Path == "/admin/auth/setting" && e.UserName == "admin");
        }
    }
}

public sealed class UiPagesTests
{
    [Fact]
    public async Task Management_pages_can_be_turned_off_while_login_keeps_working()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?> { ["SuperAdmin:UI:Pages"] = "Account" });
        var client = await app.LoginAsync("admin", "Admin#12345");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/admin/auth/users")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/auth/setting/password")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/posts")).StatusCode);
    }

    [Fact]
    public async Task UI_Enabled_false_removes_every_page()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?> { ["SuperAdmin:UI:Enabled"] = "false", ["SuperAdmin:Auth:TwoFactor"] = "Off" });
        Assert.Equal(HttpStatusCode.NotFound, (await app.Browser().GetAsync("/admin/auth/login")).StatusCode);

        // The guard still protects the area.
        var response = await app.Browser().GetAsync("/admin/posts");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }
}

public sealed class StaleCookieTests
{
    [Fact]
    public async Task Login_page_shows_the_form_for_a_revoked_session_and_keeps_the_return_url()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        var client = await app.LoginAsync("editor", "Editor#12345");
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/admin/auth/login?returnUrl=%2Fadmin%2Fposts")).StatusCode);

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>();
            var editor = await db.Users.SingleAsync(u => u.UserName == "editor");
            await scope.ServiceProvider.GetRequiredService<UserAdminService>().ForceLogoutAsync(AccessSnapshot.System, editor.Id);
        }

        var response = await client.GetAsync("/admin/auth/login?returnUrl=%2Fadmin%2Fposts");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("name=\"ReturnUrl\"", html);
        Assert.Contains("value=\"/admin/posts\"", html);
    }
}

public sealed class TimeProviderTests
{
    [Fact]
    public async Task Lockout_expires_when_the_clock_moves()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = new ConfiguredAppFactory(
            new Dictionary<string, string?> { ["SuperAdmin:Auth:MaxFailedAttempts"] = "3", ["SuperAdmin:Auth:LockoutMinutes"] = "15" },
            s => s.AddSingleton<TimeProvider>(clock));
        using (var scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<UserAdminService>().CreateAsync(AccessSnapshot.System, new UserInput
            {
                UserName = "clocky", DisplayName = "Clocky", Password = "Clocky#12345",
            });
        }

        var client = app.Browser();
        for (var i = 0; i < 3; i++)
        {
            await SampleAppFactory.PostLoginAsync(client, "clocky", "bad");
        }

        Assert.Equal(HttpStatusCode.OK, (await SampleAppFactory.PostLoginAsync(client, "clocky", "Clocky#12345")).StatusCode);

        clock.Advance(TimeSpan.FromMinutes(16));
        Assert.Equal(HttpStatusCode.Redirect, (await SampleAppFactory.PostLoginAsync(app.Browser(), "clocky", "Clocky#12345")).StatusCode);
    }
}

public sealed class AssetPathTests
{
    private static Dictionary<string, string?> AllScope(bool skip = true) => new()
    {
        ["SuperAdmin:Protection:Scope"] = "All",
        ["SuperAdmin:Protection:SkipUrlRulesForAssets"] = skip ? "true" : "false",
    };

    [Fact]
    public async Task Blazor_framework_paths_need_login_but_no_url_rule_when_the_whole_app_is_protected()
    {
        await using var app = new ConfiguredAppFactory(AllScope());
        var editor = await app.LoginAsync("editor", "Editor#12345");

        // No hub or script in Sample.Web: 404 means the guard let the request through (it was 403 before).
        Assert.Equal(HttpStatusCode.NotFound, (await editor.GetAsync("/_framework/blazor.web.js")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await editor.PostAsync("/_blazor/negotiate?negotiateVersion=1", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await editor.GetAsync("/_blazor")).StatusCode);

        // URL rules still apply everywhere else, and login is still required.
        AssertRedirect(await editor.GetAsync("/admin/auth/users"), "denied");
        AssertRedirect(await app.Browser().GetAsync("/_framework/blazor.web.js"), "login");
    }

    [Fact]
    public async Task The_exemption_can_be_turned_off()
    {
        await using var app = new ConfiguredAppFactory(AllScope(skip: false));
        var editor = await app.LoginAsync("editor", "Editor#12345");
        AssertRedirect(await editor.GetAsync("/_framework/blazor.web.js"), "denied");
    }

    private static void AssertRedirect(HttpResponseMessage response, string target)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains(target, response.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MapStaticAssets_endpoints_are_assets()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new SuperAdminOptions());
        var classifier = new SuperAdminRequestClassifier(options);
        var asset = new Microsoft.AspNetCore.Http.Endpoint(_ => Task.CompletedTask,
            new Microsoft.AspNetCore.Http.EndpointMetadataCollection(new Microsoft.AspNetCore.StaticAssets.StaticAssetDescriptor { Route = "app.abc123.css", AssetPath = "app.css" }), "app.css");
        Assert.True(classifier.IsAssetRequest("/app.abc123.css", asset));
        Assert.True(classifier.IsAssetRequest("/_blazor/negotiate", null));
        Assert.False(classifier.IsAssetRequest("/_blazorx", null));
        Assert.False(classifier.IsAssetRequest("/reports", null));
    }

    [Fact]
    public async Task UI_stylesheets_load_on_the_sign_in_page_when_the_whole_app_is_protected()
    {
        var settings = AllScope();
        settings["SuperAdmin:UI:Stylesheets:0"] = "~/brand.css";
        settings["SuperAdmin:UI:Stylesheets:1"] = "/css/extra.css?v=2";
        settings["SuperAdmin:UI:Stylesheets:2"] = "https://cdn.example.com/x.css";
        await using var app = new ConfiguredAppFactory(settings);
        var anonymous = app.Browser();

        Assert.Contains("href=\"/brand.css\"", await anonymous.GetStringAsync("/admin/auth/login"));

        // Sample.Web has no such files: 404 means the guard let the anonymous request through.
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/brand.css")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/css/extra.css")).StatusCode);

        // Anything not listed still needs login.
        AssertRedirect(await anonymous.GetAsync("/other.css"), "login");
        AssertRedirect(await anonymous.GetAsync("/css/extra.css/x"), "login");
    }

    [Fact]
    public async Task UI_scripts_load_on_the_sign_in_page_when_the_whole_app_is_protected()
    {
        var settings = AllScope();
        settings["SuperAdmin:UI:Scripts:0"] = "~/brand.js";
        settings["SuperAdmin:UI:Scripts:1"] = "https://cdn.example.com/x.js";
        await using var app = new ConfiguredAppFactory(settings);
        var anonymous = app.Browser();

        Assert.Contains("src=\"/brand.js\"", await anonymous.GetStringAsync("/admin/auth/login"));

        // Sample.Web has no such file: 404 means the guard let the anonymous request through.
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/brand.js")).StatusCode);
        AssertRedirect(await anonymous.GetAsync("/other.js"), "login");
        AssertRedirect(await anonymous.GetAsync("/x.js"), "login");
    }

    [Fact]
    public void Fingerprinted_UI_stylesheets_are_public()
    {
        var o = new SuperAdminOptions();
        o.UI.Stylesheets.AddRange(new[] { "~/app.css", "https://cdn.example.com/app2.css", "//cdn.example.com/app3.css" });
        var classifier = new SuperAdminRequestClassifier(Microsoft.Extensions.Options.Options.Create(o));
        Microsoft.AspNetCore.Http.Endpoint Asset(string route, string path) => new(_ => Task.CompletedTask,
            new Microsoft.AspNetCore.Http.EndpointMetadataCollection(new Microsoft.AspNetCore.StaticAssets.StaticAssetDescriptor { Route = route, AssetPath = path }), path);

        Assert.True(classifier.IsAnonymous("/app.css", null));
        Assert.True(classifier.IsAnonymous("/APP.css", null));
        Assert.True(classifier.IsAnonymous("/app.abc123.css", Asset("app.abc123.css", "app.css")));
        Assert.False(classifier.IsAnonymous("/other.abc123.css", Asset("other.abc123.css", "other.css")));
        Assert.False(classifier.IsAnonymous("/app2.css", null));
        Assert.False(classifier.IsAnonymous("/app3.css", null));
    }
}
