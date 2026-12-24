using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Domain;

namespace SuperAdmin.Rbac.Data;

/// <summary>
/// EF Core context for the plugin tables. Provider independent: the host chooses
/// SQL Server, PostgreSQL, MySQL, SQLite, ... in <c>AddSuperAdmin(db => db.UseXxx(...))</c>.
/// </summary>
public class SuperAdminDbContext : DbContext
{
    public SuperAdminDbContext(DbContextOptions<SuperAdminDbContext> options, IOptions<SuperAdminOptions> superAdminOptions)
        : base(options)
    {
        var db = superAdminOptions.Value.Database;
        TablePrefix = db.TablePrefix ?? "";
        Schema = string.IsNullOrWhiteSpace(db.Schema) ? null : db.Schema.Trim();
    }

    internal string TablePrefix { get; }
    internal string? Schema { get; }

    public DbSet<SaUser> Users => Set<SaUser>();
    public DbSet<SaRole> Roles => Set<SaRole>();
    public DbSet<SaPermission> Permissions => Set<SaPermission>();
    public DbSet<SaPermissionRoute> PermissionRoutes => Set<SaPermissionRoute>();
    public DbSet<SaMenu> Menus => Set<SaMenu>();
    public DbSet<SaUserRole> UserRoles => Set<SaUserRole>();
    public DbSet<SaRolePermission> RolePermissions => Set<SaRolePermission>();
    public DbSet<SaUserPermission> UserPermissions => Set<SaUserPermission>();
    public DbSet<SaRoleMenu> RoleMenus => Set<SaRoleMenu>();
    public DbSet<SaOperationLog> OperationLogs => Set<SaOperationLog>();
    public DbSet<SaSetting> Settings => Set<SaSetting>();
    public DbSet<SaChange> Changes => Set<SaChange>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configuration)
    {
        // Every DateTime is stored and read as UTC. Without this, providers such as SQL Server and SQLite
        // return DateTimeKind.Unspecified and host code that calls ToLocalTime() shifts the value twice.
        // Properties<DateTime>() also covers DateTime? properties.
        configuration.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        if (Schema is not null)
        {
            b.HasDefaultSchema(Schema);
        }

        string T(string name) => TablePrefix + name;

        b.Entity<SaUser>(e =>
        {
            e.ToTable(T("users"));
            e.HasKey(x => x.Id);
            e.Property(x => x.UserName).HasMaxLength(190).IsRequired();
            e.Property(x => x.NormalizedUserName).HasMaxLength(190).IsRequired();
            e.HasIndex(x => x.NormalizedUserName).IsUnique();
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.DisplayName).HasMaxLength(100).IsRequired();
            e.Property(x => x.PasswordHash).HasMaxLength(256).IsRequired();
            e.Property(x => x.AvatarUrl).HasMaxLength(500);
            e.Property(x => x.SecurityStamp).HasMaxLength(64).IsRequired();
            e.Property(x => x.LastLoginIp).HasMaxLength(45);
            e.Property(x => x.ConcurrencyStamp).HasMaxLength(64).IsConcurrencyToken();
            e.Property(x => x.Attributes);
            e.Property(x => x.TwoFactorSecret).HasMaxLength(500);
            e.Property(x => x.TwoFactorRecoveryCodes).HasMaxLength(1000);
            e.Ignore(x => x.TwoFactorEnabled);
        });

        b.Entity<SaRole>(e =>
        {
            e.ToTable(T("roles"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.Slug).HasMaxLength(100).IsRequired();
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.Level).HasDefaultValue(0);
            e.Property(x => x.ConcurrencyStamp).HasMaxLength(64).IsConcurrencyToken();
            e.HasIndex(x => x.Name).IsUnique();
            e.HasIndex(x => x.Slug).IsUnique();
        });

        b.Entity<SaPermission>(e =>
        {
            e.ToTable(T("permissions"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.Slug).HasMaxLength(150).IsRequired();
            e.Property(x => x.GroupName).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(500);
            e.HasIndex(x => x.Slug).IsUnique();
        });

        b.Entity<SaPermissionRoute>(e =>
        {
            e.ToTable(T("permission_routes"));
            e.HasKey(x => x.Id);
            // Through the property setter, so a NULL from Oracle becomes "".
            e.Property(x => x.HttpMethods).HasMaxLength(100).IsRequired().UsePropertyAccessMode(PropertyAccessMode.Property);
            e.Property(x => x.PathPattern).HasMaxLength(500).IsRequired();
            e.HasOne(x => x.Permission).WithMany(p => p.Routes)
                .HasForeignKey(x => x.PermissionId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.PermissionId);
        });

        b.Entity<SaMenu>(e =>
        {
            e.ToTable(T("menus"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(100).IsRequired();
            e.Property(x => x.Icon).HasMaxLength(100).IsRequired();
            e.Property(x => x.Url).HasMaxLength(500);
            e.Property(x => x.Target).HasMaxLength(20).IsRequired();
            e.HasOne(x => x.Parent).WithMany(x => x.Children)
                .HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Permission).WithMany()
                .HasForeignKey(x => x.PermissionId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.ParentId, x.SortOrder });
        });

        b.Entity<SaUserRole>(e =>
        {
            e.ToTable(T("user_roles"));
            e.HasKey(x => new { x.UserId, x.RoleId });
            e.HasOne(x => x.User).WithMany(u => u.Roles).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Role).WithMany(r => r.Users).HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SaRolePermission>(e =>
        {
            e.ToTable(T("role_permissions"));
            e.HasKey(x => new { x.RoleId, x.PermissionId });
            e.HasOne(x => x.Role).WithMany(r => r.Permissions).HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Permission).WithMany(p => p.Roles).HasForeignKey(x => x.PermissionId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SaUserPermission>(e =>
        {
            e.ToTable(T("user_permissions"));
            e.HasKey(x => new { x.UserId, x.PermissionId });
            e.HasOne(x => x.User).WithMany(u => u.Permissions).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Permission).WithMany(p => p.Users).HasForeignKey(x => x.PermissionId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SaRoleMenu>(e =>
        {
            e.ToTable(T("role_menus"));
            e.HasKey(x => new { x.RoleId, x.MenuId });
            e.HasOne(x => x.Role).WithMany(r => r.Menus).HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Menu).WithMany(m => m.Roles).HasForeignKey(x => x.MenuId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SaOperationLog>(e =>
        {
            e.ToTable(T("operation_logs"));
            e.HasKey(x => x.Id);
            e.Property(x => x.UserName).HasMaxLength(190);
            e.Property(x => x.Method).HasMaxLength(10).IsRequired();
            e.Property(x => x.Path).HasMaxLength(500).IsRequired();
            e.Property(x => x.QueryString).HasMaxLength(1000);
            e.Property(x => x.Ip).HasMaxLength(45);
            e.Property(x => x.UserAgent).HasMaxLength(500);
            e.HasIndex(x => x.CreatedAt);
            e.HasIndex(x => new { x.UserId, x.CreatedAt });
        });

        b.Entity<SaSetting>(e =>
        {
            e.ToTable(T("settings"));
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.Value).IsRequired();
        });

        b.Entity<SaChange>(e =>
        {
            e.ToTable(T("change_history"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Batch).HasMaxLength(36).IsRequired();
            e.Property(x => x.UserName).HasMaxLength(190);
            e.Property(x => x.Ip).HasMaxLength(45);
            e.Property(x => x.Path).HasMaxLength(500);
            e.Property(x => x.Action).HasMaxLength(20).IsRequired();
            e.Property(x => x.SubjectType).HasMaxLength(190).IsRequired();
            e.Property(x => x.SubjectId).HasMaxLength(190).IsRequired();
            e.Property(x => x.Relation).HasMaxLength(190);
            e.HasIndex(x => x.Batch);
            e.HasIndex(x => new { x.SubjectType, x.SubjectId });
            e.HasIndex(x => x.CreatedAt);
        });

        if (DatabaseProvider.Of(this) == DatabaseKind.Oracle)
        {
            ConfigureOracle(b);
        }
    }

    private static void ConfigureOracle(ModelBuilder b)
    {
        // Oracle stores '' as NULL, so an empty HttpMethods ("any method") would break NOT NULL.
        b.Entity<SaPermissionRoute>().Property(x => x.HttpMethods).IsRequired(false);

        // Oracle maps strings without a maximum length to NVARCHAR2(2000). Use NCLOB, so JSON attributes,
        // logged input and settings are not cut off. These columns are never filtered or sorted on.
        foreach (var property in b.Model.GetEntityTypes().SelectMany(e => e.GetProperties()))
        {
            if (property.ClrType == typeof(string)
                && property.GetMaxLength() is null
                && property.FindAnnotation(RelationalAnnotationNames.ColumnType) is null)
            {
                property.SetColumnType("NCLOB");
            }
        }
    }
}

internal sealed class UtcDateTimeConverter : ValueConverter<DateTime, DateTime>
{
    public UtcDateTimeConverter()
        : base(v => ToUtc(v), v => DateTime.SpecifyKind(v, DateTimeKind.Utc))
    {
    }

    internal static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}

/// <summary>Keeps one EF model per table prefix / schema combination.</summary>
internal sealed class SuperAdminModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) =>
        context is SuperAdminDbContext sa
            ? (context.GetType(), sa.TablePrefix, sa.Schema, designTime)
            : (context.GetType(), designTime);
}
