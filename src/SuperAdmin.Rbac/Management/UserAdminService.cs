using System.Linq.Expressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authentication;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Caching;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Events;
using SuperAdmin.Rbac.Hierarchy;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.Management;

public sealed class UserInput
{
    /// <summary>
    /// Create only, optional: keep this id when importing users from another system.
    /// Null or 0 lets the database assign one.
    /// </summary>
    public int? Id { get; set; }

    public string UserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? Email { get; set; }
    public string? AvatarUrl { get; set; }

    /// <summary>Required on create unless <see cref="PasswordHash"/> is set. On update, empty keeps the current password.</summary>
    public string? Password { get; set; }

    /// <summary>
    /// An existing ASP.NET Core Identity password hash (<c>PasswordHasher</c> v2 or v3 format), for imports.
    /// Use it instead of <see cref="Password"/>, never together. The user keeps their current password.
    /// </summary>
    public string? PasswordHash { get; set; }

    /// <summary>Create only, optional: keep an existing lockout when importing users.</summary>
    public DateTime? LockoutEnd { get; set; }

    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
    public List<int> RoleIds { get; set; } = new();
    public List<int> PermissionIds { get; set; } = new();

    /// <summary>
    /// The user above in the user hierarchy. Null keeps the parent on update; a new user then goes below the admin who creates it,
    /// or below the top user when a super administrator does.
    /// </summary>
    public int? ParentId { get; set; }

    /// <summary>The user's own values of the hierarchy switches. Null keeps the current ones. Only super administrators change them.</summary>
    public UserSwitches? Switches { get; set; }

    /// <summary>Extra fields (mobile, employee id, ...). On update, null keeps the current values; a dictionary replaces them.</summary>
    public Dictionary<string, string?>? Attributes { get; set; }
}

/// <summary>A user's own values of the hierarchy switches. Null follows the panel's setting.</summary>
public sealed class UserSwitches
{
    public bool? InheritPermissions { get; set; }
    public bool? InheritRows { get; set; }
    public bool? LimitUsers { get; set; }
}

public sealed class ProfileInput
{
    public string DisplayName { get; set; } = "";
    public string? Email { get; set; }
    public string? AvatarUrl { get; set; }
}

/// <summary>
/// User management with server-side safety rules. Every write clears the access cache.
/// Each call uses its own short-lived <see cref="SuperAdminDbContext"/>, so the service is safe in Blazor Server circuits.
/// </summary>
public sealed class UserAdminService
{
    private readonly IDbContextFactory<SuperAdminDbContext> _dbs;
    private readonly IRbacCache _cache;
    private readonly IPasswordHasher<SaUser> _hasher;
    private readonly IOptionsMonitor<SuperAdminOptions> _options;
    private readonly SuperAdminEventDispatcher _events;
    private readonly TimeProvider _time;
    private readonly IPanelSettings _settings;

    public UserAdminService(
        IDbContextFactory<SuperAdminDbContext> dbs,
        IRbacCache cache,
        IPasswordHasher<SaUser> hasher,
        IOptionsMonitor<SuperAdminOptions> options,
        SuperAdminEventDispatcher events,
        TimeProvider time,
        IPanelSettings settings)
    {
        _dbs = dbs;
        _cache = cache;
        _hasher = hasher;
        _options = options;
        _events = events;
        _time = time;
        _settings = settings;
    }

    /// <summary>Every user. For what an admin may see, pass the admin (see the other overload).</summary>
    public async Task<PagedResult<SaUser>> ListAsync(string? search, int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return await ListAsync(db, null, search, page, pageSize, ct);
    }

    /// <summary>The users that the admin manages: with the user hierarchy and "Limit users page" on, the admin and the users below.</summary>
    public async Task<PagedResult<SaUser>> ListAsync(AccessSnapshot actor, string? search, int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return await ListAsync(db, (await RulesForAsync(db, actor, ct)).Manageable(), search, page, pageSize, ct);
    }

    private static async Task<PagedResult<SaUser>> ListAsync(
        SuperAdminDbContext db, IReadOnlyList<int>? only, string? search, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        var query = db.Users.AsNoTracking();
        if (only is not null)
        {
            // In parts: Oracle takes at most 1000 values in a list.
            Expression<Func<SaUser, bool>>? any = null;
            foreach (var ids in only.Chunk(500))
            {
                Expression<Func<SaUser, bool>> part = u => ids.Contains(u.Id);
                any = any is null
                    ? part
                    : Expression.Lambda<Func<SaUser, bool>>(Expression.OrElse(any.Body, Expression.Invoke(part, any.Parameters)), any.Parameters);
            }

            query = query.Where(any!);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            // UPPER on both sides: case-insensitive on every database (PostgreSQL and Oracle compare case-sensitively).
            var n = search.Trim().ToUpperInvariant();
            query = query.Where(u => u.NormalizedUserName.Contains(n) || u.DisplayName.ToUpper().Contains(n) || (u.Email != null && u.Email.ToUpper().Contains(n)));
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .Include(u => u.Roles).ThenInclude(r => r.Role)
            .OrderBy(u => u.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);
        return new PagedResult<SaUser>(items, total, page, pageSize);
    }

    public async Task<SaUser?> GetAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return await db.Users.AsNoTracking()
            .Include(u => u.Roles).ThenInclude(r => r.Role)
            .Include(u => u.Permissions).ThenInclude(p => p.Permission)
            .FirstOrDefaultAsync(u => u.Id == id, ct);
    }

    /// <summary>The hierarchy for a page: what this admin may do, with the tree as it is now.</summary>
    internal async Task<HierarchyRules> RulesForAsync(AccessSnapshot actor, CancellationToken ct)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return await RulesForAsync(db, actor, ct);
    }

    private async Task<HierarchyRules> RulesForAsync(SuperAdminDbContext db, AccessSnapshot actor, CancellationToken ct) =>
        await HierarchyRules.LoadAsync(db, actor, (await _settings.GetAsync(ct)).Hierarchy, ct);

    /// <summary>The permissions that a user has through the users below, with the names of those users.</summary>
    internal async Task<IReadOnlyList<(string Permission, IReadOnlyList<string> From)>> InheritedPermissionsAsync(SaUser user, CancellationToken ct)
    {
        var settings = (await _settings.GetAsync(ct)).Hierarchy;
        if (!settings.Enabled || !(user.InheritPermissions ?? settings.InheritPermissions))
        {
            return Array.Empty<(string, IReadOnlyList<string>)>();
        }

        await using var db = await _dbs.CreateDbContextAsync(ct);
        var found = new List<(string Permission, string User)>();
        foreach (var ids in (await UserTree.LoadAsync(db, ct)).Below(user.Id).Chunk(500))
        {
            found.AddRange((await db.UserPermissions.AsNoTracking()
                    .Where(p => ids.Contains(p.UserId))
                    .Select(p => new { p.Permission!.Name, p.User!.DisplayName })
                    .ToListAsync(ct))
                .Concat(await db.UserRoles.AsNoTracking()
                    .Where(r => ids.Contains(r.UserId) && !r.Role!.IsSuperAdmin)
                    .SelectMany(r => r.Role!.Permissions, (r, p) => new { p.Permission!.Name, r.User!.DisplayName })
                    .ToListAsync(ct))
                .Select(x => (x.Name, x.DisplayName)));
        }

        return found.GroupBy(f => f.Permission)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, (IReadOnlyList<string>)g.Select(f => f.User).Distinct().ToList()))
            .ToList();
    }

    public async Task<SaUser> CreateAsync(AccessSnapshot actor, UserInput input, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var userName = Rules.RequireText(input.UserName, "User name", 190);
        var normalized = SaUser.Normalize(userName);
        if (await db.Users.AnyAsync(u => u.NormalizedUserName == normalized, ct))
        {
            throw new SuperAdminValidationException($"The user name '{userName}' is already taken.");
        }

        var explicitId = input.Id is > 0 ? input.Id : null;
        if (explicitId is int requestedId && await db.Users.AnyAsync(u => u.Id == requestedId, ct))
        {
            throw new SuperAdminValidationException($"A user with id {requestedId} already exists.");
        }

        var importedHash = ValidateImportedHash(input);
        if (importedHash is null)
        {
            PasswordPolicy.Validate(input.Password, _options.CurrentValue.Auth);
        }

        var roleIds = await ExistingRoleIdsAsync(db, input.RoleIds, ct);
        var permissionIds = await ExistingPermissionIdsAsync(db, input.PermissionIds, ct);
        await Rules.EnsureCanGrantAsync(db, actor, roleIds, permissionIds, ct);
        var hierarchy = await RulesForAsync(db, actor, ct);
        roleIds = hierarchy.RolesFor(null, roleIds, await RolesAsync(db, hierarchy, ct));
        permissionIds = hierarchy.PermissionsFor(permissionIds, null, self: false);

        var now = Now();
        var user = new SaUser
        {
            UserName = userName,
            NormalizedUserName = normalized,
            DisplayName = Rules.RequireText(input.DisplayName, "Name", 100),
            Email = Rules.OptionalText(input.Email, "Email", 256),
            AvatarUrl = Rules.OptionalText(input.AvatarUrl, "Avatar URL", 500),
            IsActive = input.IsActive,
            MustChangePassword = input.MustChangePassword,
            LockoutEnd = input.LockoutEnd,
            ParentId = hierarchy.ParentFor(null, input.ParentId),
            CreatedAt = now,
            UpdatedAt = now,
        };
        SetSwitches(actor, user, input.Switches);
        user.SetAttributes(input.Attributes);
        user.PasswordHash = importedHash ?? _hasher.HashPassword(user, input.Password!);
        user.Roles.AddRange(roleIds.Select(id => new SaUserRole { RoleId = id }));
        user.Permissions.AddRange(permissionIds.Select(id => new SaUserPermission { PermissionId = id }));

        // The id must be set before Add: EF does not allow changing the key of a tracked entity.
        user.Id = explicitId ?? 0;
        db.Users.Add(user);
        if (explicitId is not null)
        {
            await SaveWithExplicitIdAsync(db, ct);
        }
        else
        {
            await db.SaveChangesAsync(ct);
        }

        await _cache.InvalidateAsync(ct);
        await _events.UserChangedAsync(new UserChangedEvent(UserChangeKind.Created, user.Id, user.UserName, EventActor.From(actor), _time.GetUtcNow()), ct);
        return user;
    }

    public async Task UpdateAsync(AccessSnapshot actor, int id, UserInput input, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var user = await db.Users
            .Include(u => u.Roles).ThenInclude(r => r.Role)
            .Include(u => u.Permissions)
            .FirstOrDefaultAsync(u => u.Id == id, ct)
            ?? throw new SuperAdminValidationException("User not found.");

        var hierarchy = await RulesForAsync(db, actor, ct);
        var superRoleIds = await Rules.SuperAdminRoleIdsAsync(db, ct);
        var wasSuperAdmin = user.IsActive && user.Roles.Any(r => superRoleIds.Contains(r.RoleId));
        if (user.Roles.Any(r => superRoleIds.Contains(r.RoleId)) && !actor.IsSuperAdmin)
        {
            throw new SuperAdminValidationException("Only super administrators can change a super administrator account.");
        }

        if (!hierarchy.CanManage(user))
        {
            throw new SuperAdminValidationException(HierarchyRules.DeniedUser);
        }

        if (actor.UserId == id && !input.IsActive)
        {
            throw new SuperAdminValidationException("You cannot deactivate your own account.");
        }

        var userName = Rules.RequireText(input.UserName, "User name", 190);
        var normalized = SaUser.Normalize(userName);
        if (await db.Users.AnyAsync(u => u.NormalizedUserName == normalized && u.Id != id, ct))
        {
            throw new SuperAdminValidationException($"The user name '{userName}' is already taken.");
        }

        var importedHash = ValidateImportedHash(input);
        var roleIds = await ExistingRoleIdsAsync(db, input.RoleIds, ct);
        var permissionIds = await ExistingPermissionIdsAsync(db, input.PermissionIds, ct);
        var currentRoles = user.Roles.Select(r => r.RoleId).ToHashSet();
        var currentPermissions = user.Permissions.Select(p => p.PermissionId).ToHashSet();
        await Rules.EnsureCanGrantAsync(
            db, actor, roleIds.Where(r => !currentRoles.Contains(r)), permissionIds.Where(p => !currentPermissions.Contains(p)), ct);
        roleIds = hierarchy.RolesFor(user, roleIds, await RolesAsync(db, hierarchy, ct));
        permissionIds = hierarchy.PermissionsFor(permissionIds, currentPermissions, hierarchy.IsSelf(user));
        user.ParentId = hierarchy.ParentFor(user, input.ParentId);
        SetSwitches(actor, user, input.Switches);

        var willBeSuperAdmin = input.IsActive && roleIds.Any(superRoleIds.Contains);
        if (wasSuperAdmin && !willBeSuperAdmin && await Rules.CountActiveSuperAdminsAsync(db, id, null, ct) == 0)
        {
            throw new SuperAdminValidationException("This is the last active super administrator. Keep at least one.");
        }

        if (actor.UserId == id && wasSuperAdmin && !willBeSuperAdmin)
        {
            throw new SuperAdminValidationException("You cannot remove your own super administrator role.");
        }

        user.UserName = userName;
        user.NormalizedUserName = normalized;
        user.DisplayName = Rules.RequireText(input.DisplayName, "Name", 100);
        user.Email = Rules.OptionalText(input.Email, "Email", 256);
        user.AvatarUrl = Rules.OptionalText(input.AvatarUrl, "Avatar URL", 500);
        user.MustChangePassword = input.MustChangePassword;
        if (input.Attributes is not null)
        {
            user.SetAttributes(input.Attributes);
        }

        if (importedHash is not null)
        {
            user.PasswordHash = importedHash;
            user.SecurityStamp = Stamp.New();
        }
        else if (!string.IsNullOrEmpty(input.Password))
        {
            PasswordPolicy.Validate(input.Password, _options.CurrentValue.Auth);
            user.PasswordHash = _hasher.HashPassword(user, input.Password);
            user.SecurityStamp = Stamp.New();
        }

        if (user.IsActive && !input.IsActive)
        {
            user.SecurityStamp = Stamp.New();
        }

        user.IsActive = input.IsActive;
        user.Roles.RemoveAll(r => !roleIds.Contains(r.RoleId));
        user.Roles.AddRange(roleIds.Where(r => !currentRoles.Contains(r)).Select(r => new SaUserRole { UserId = id, RoleId = r }));
        user.Permissions.RemoveAll(p => !permissionIds.Contains(p.PermissionId));
        user.Permissions.AddRange(permissionIds.Where(p => !currentPermissions.Contains(p)).Select(p => new SaUserPermission { UserId = id, PermissionId = p }));
        user.ConcurrencyStamp = Stamp.New();
        user.UpdatedAt = Now();

        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        await _events.UserChangedAsync(new UserChangedEvent(UserChangeKind.Updated, user.Id, user.UserName, EventActor.From(actor), _time.GetUtcNow()), ct);
    }

    public async Task DeleteAsync(AccessSnapshot actor, int id, CancellationToken ct = default)
    {
        if (actor.UserId == id)
        {
            throw new SuperAdminValidationException("You cannot delete your own account.");
        }

        await using var db = await _dbs.CreateDbContextAsync(ct);
        var user = await db.Users
            .Include(u => u.Roles).ThenInclude(r => r.Role)
            .Include(u => u.Permissions)
            .FirstOrDefaultAsync(u => u.Id == id, ct)
            ?? throw new SuperAdminValidationException("User not found.");

        var superRoleIds = await Rules.SuperAdminRoleIdsAsync(db, ct);
        if (user.Roles.Any(r => superRoleIds.Contains(r.RoleId)))
        {
            if (!actor.IsSuperAdmin)
            {
                throw new SuperAdminValidationException("Only super administrators can delete a super administrator account.");
            }

            if (user.IsActive && await Rules.CountActiveSuperAdminsAsync(db, id, null, ct) == 0)
            {
                throw new SuperAdminValidationException("This is the last active super administrator. Keep at least one.");
            }
        }

        var hierarchy = await RulesForAsync(db, actor, ct);
        if (!hierarchy.CanManage(user))
        {
            throw new SuperAdminValidationException(HierarchyRules.DeniedUser);
        }

        if (hierarchy.Enabled && id == hierarchy.Root)
        {
            throw new SuperAdminValidationException("The user at the top of the tree cannot be deleted.");
        }

        // The users below move one level up.
        var above = user.ParentId ?? (hierarchy.Root == id ? null : hierarchy.Root);
        foreach (var child in await db.Users.Where(u => u.ParentId == id).ToListAsync(ct))
        {
            child.ParentId = above == child.Id ? null : above;
        }

        db.Users.Remove(user);
        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        await _events.UserChangedAsync(new UserChangedEvent(UserChangeKind.Deleted, user.Id, user.UserName, EventActor.From(actor), _time.GetUtcNow()), ct);
    }

    public async Task UnlockAsync(AccessSnapshot actor, int id, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var user = await LoadForAdminActionAsync(db, actor, id, ct);
        user.LockoutEnd = null;
        user.AccessFailedCount = 0;
        user.UpdatedAt = Now();
        await db.SaveChangesAsync(ct);
        await _events.UserChangedAsync(new UserChangedEvent(UserChangeKind.Unlocked, user.Id, user.UserName, EventActor.From(actor), _time.GetUtcNow()), ct);
    }

    /// <summary>Signs the user out of every session, including open Blazor circuits (on their next revalidation).</summary>
    public async Task ForceLogoutAsync(AccessSnapshot actor, int id, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var user = await LoadForAdminActionAsync(db, actor, id, ct);
        user.SecurityStamp = Stamp.New();
        user.UpdatedAt = Now();
        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        await _events.UserChangedAsync(new UserChangedEvent(UserChangeKind.ForcedLogout, user.Id, user.UserName, EventActor.From(actor), _time.GetUtcNow()), ct);
    }

    /// <summary>
    /// Turns two-factor sign-in off for a user who lost their authenticator app and recovery codes,
    /// and signs them out of every session. They can set it up again after signing in with the password.
    /// </summary>
    public async Task ResetTwoFactorAsync(AccessSnapshot actor, int id, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var user = await LoadForAdminActionAsync(db, actor, id, ct);
        TwoFactorService.Clear(user);
        user.SecurityStamp = Stamp.New();
        user.ConcurrencyStamp = Stamp.New();
        user.UpdatedAt = Now();
        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        await _events.UserChangedAsync(new UserChangedEvent(UserChangeKind.TwoFactorReset, user.Id, user.UserName, EventActor.From(actor), _time.GetUtcNow()), ct);
    }

    /// <summary>Updates name, email and avatar of the signed-in user.</summary>
    public async Task UpdateProfileAsync(AccessSnapshot actor, ProfileInput input, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == actor.UserId, ct)
                   ?? throw new SuperAdminValidationException("User not found.");
        user.DisplayName = Rules.RequireText(input.DisplayName, "Name", 100);
        user.Email = Rules.OptionalText(input.Email, "Email", 256);
        user.AvatarUrl = Rules.OptionalText(input.AvatarUrl, "Avatar URL", 500);
        user.ConcurrencyStamp = Stamp.New();
        user.UpdatedAt = Now();
        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        await _events.UserChangedAsync(new UserChangedEvent(UserChangeKind.ProfileUpdated, user.Id, user.UserName, EventActor.From(actor), _time.GetUtcNow()), ct);
    }

    private DateTime Now() => _time.GetUtcNow().UtcDateTime;

    /// <summary>Returns the imported hash, or null when the input uses a plain password.</summary>
    private static string? ValidateImportedHash(UserInput input)
    {
        var hash = input.PasswordHash?.Trim();
        if (string.IsNullOrEmpty(hash))
        {
            return null;
        }

        if (!string.IsNullOrEmpty(input.Password))
        {
            throw new SuperAdminValidationException("Set either a password or a password hash, not both.");
        }

        if (hash.Length > 256)
        {
            throw new SuperAdminValidationException("The password hash must be at most 256 characters.");
        }

        // ASP.NET Core Identity PasswordHasher: base64, first byte 0x00 (v2) or 0x01 (v3).
        var buffer = new byte[hash.Length];
        if (!Convert.TryFromBase64String(hash, buffer, out var written) || written < 2 || buffer[0] > 0x01)
        {
            throw new SuperAdminValidationException("The password hash is not an ASP.NET Core Identity (PasswordHasher v2/v3) hash.");
        }

        return hash;
    }

    /// <summary>Inserts rows with a caller-provided identity value on every supported provider.</summary>
    private static async Task SaveWithExplicitIdAsync(SuperAdminDbContext db, CancellationToken ct)
    {
        var entity = db.Model.FindEntityType(typeof(SaUser))!;
        var sql = db.GetService<ISqlGenerationHelper>();
        var table = sql.DelimitIdentifier(entity.GetTableName()!, entity.GetSchema());
        var provider = DatabaseProvider.Of(db);
        var column = sql.DelimitIdentifier(entity.FindProperty(nameof(SaUser.Id))!.GetColumnName());

        // Only identifiers from the EF model (delimited by the provider) go into these statements, never user input.
        if (provider == DatabaseKind.SqlServer)
        {
            var identityOn = "SET IDENTITY_INSERT " + table + " ON";
            var identityOff = "SET IDENTITY_INSERT " + table + " OFF";
            var strategy = db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await db.Database.ExecuteSqlRawAsync(identityOn, ct);
                await db.SaveChangesAsync(ct);
                await db.Database.ExecuteSqlRawAsync(identityOff, ct);
                await tx.CommitAsync(ct);
            });
            return;
        }

        await db.SaveChangesAsync(ct);

        // MySQL and SQLite move their auto-increment counter past an explicit id themselves.
        if (provider == DatabaseKind.Oracle)
        {
            // Move the identity past the highest id, so later inserts do not collide. (DDL: Oracle commits here.)
            var resetIdentity = "ALTER TABLE " + table + " MODIFY " + column + " GENERATED BY DEFAULT ON NULL AS IDENTITY (START WITH LIMIT VALUE)";
            await db.Database.ExecuteSqlRawAsync(resetIdentity, ct);
        }

        if (provider == DatabaseKind.PostgreSql)
        {
            // Move the identity sequence past the imported id, so later inserts do not collide.
            var tableLiteral = table.Replace("'", "''", StringComparison.Ordinal);
            var resetSequence =
                $"SELECT setval(pg_get_serial_sequence('{tableLiteral}', '{nameof(SaUser.Id)}'), (SELECT MAX({column}) FROM {table}))";
            await db.Database.ExecuteSqlRawAsync(resetSequence, ct);
        }
    }

    private static void SetSwitches(AccessSnapshot actor, SaUser user, UserSwitches? switches)
    {
        if (switches is null)
        {
            return;
        }

        if (!actor.IsSuperAdmin
            && (switches.InheritPermissions, switches.InheritRows, switches.LimitUsers) != (user.InheritPermissions, user.InheritRows, user.LimitUsers))
        {
            throw new SuperAdminValidationException("Only super administrators change the hierarchy switches of a user.");
        }

        (user.InheritPermissions, user.InheritRows, user.LimitUsers) = (switches.InheritPermissions, switches.InheritRows, switches.LimitUsers);
    }

    /// <summary>Every role, for the rules. Nobody asks for them while the hierarchy limits nothing.</summary>
    private static async Task<IReadOnlyCollection<SaRole>> RolesAsync(SuperAdminDbContext db, HierarchyRules hierarchy, CancellationToken ct) =>
        hierarchy.Restricts ? await db.Roles.AsNoTracking().ToListAsync(ct) : Array.Empty<SaRole>();

    private async Task<SaUser> LoadForAdminActionAsync(SuperAdminDbContext db, AccessSnapshot actor, int id, CancellationToken ct)
    {
        var user = await db.Users.Include(u => u.Roles).ThenInclude(r => r.Role).FirstOrDefaultAsync(u => u.Id == id, ct)
                   ?? throw new SuperAdminValidationException("User not found.");
        var superRoleIds = await Rules.SuperAdminRoleIdsAsync(db, ct);
        if (!actor.IsSuperAdmin && user.Roles.Any(r => superRoleIds.Contains(r.RoleId)))
        {
            throw new SuperAdminValidationException("Only super administrators can change a super administrator account.");
        }

        if (!(await RulesForAsync(db, actor, ct)).CanManage(user))
        {
            throw new SuperAdminValidationException(HierarchyRules.DeniedUser);
        }

        return user;
    }

    private static async Task<List<int>> ExistingRoleIdsAsync(SuperAdminDbContext db, IEnumerable<int>? ids, CancellationToken ct)
    {
        var list = ids?.Distinct().ToList() ?? new List<int>();
        return list.Count == 0 ? list : await db.Roles.Where(r => list.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);
    }

    private static async Task<List<int>> ExistingPermissionIdsAsync(SuperAdminDbContext db, IEnumerable<int>? ids, CancellationToken ct)
    {
        var list = ids?.Distinct().ToList() ?? new List<int>();
        return list.Count == 0 ? list : await db.Permissions.Where(p => list.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct);
    }
}
