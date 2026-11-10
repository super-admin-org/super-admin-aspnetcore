using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authentication;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Caching;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;

namespace SuperAdmin.Rbac.Management;

public sealed class UserInput
{
    public string UserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? Email { get; set; }
    public string? AvatarUrl { get; set; }

    /// <summary>Required on create. On update, empty keeps the current password.</summary>
    public string? Password { get; set; }

    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
    public List<int> RoleIds { get; set; } = new();
    public List<int> PermissionIds { get; set; } = new();
}

public sealed class ProfileInput
{
    public string DisplayName { get; set; } = "";
    public string? Email { get; set; }
    public string? AvatarUrl { get; set; }
}

/// <summary>User management with server-side safety rules. Every write clears the access cache.</summary>
public sealed class UserAdminService
{
    private readonly SuperAdminDbContext _db;
    private readonly IRbacCache _cache;
    private readonly IPasswordHasher<SaUser> _hasher;
    private readonly IOptionsMonitor<SuperAdminOptions> _options;

    public UserAdminService(SuperAdminDbContext db, IRbacCache cache, IPasswordHasher<SaUser> hasher, IOptionsMonitor<SuperAdminOptions> options)
    {
        _db = db;
        _cache = cache;
        _hasher = hasher;
        _options = options;
    }

    public async Task<PagedResult<SaUser>> ListAsync(string? search, int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        var query = _db.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            var n = s.ToUpperInvariant();
            query = query.Where(u => u.NormalizedUserName.Contains(n) || u.DisplayName.Contains(s) || (u.Email != null && u.Email.Contains(s)));
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .Include(u => u.Roles).ThenInclude(r => r.Role)
            .OrderBy(u => u.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);
        return new PagedResult<SaUser>(items, total, page, pageSize);
    }

    public Task<SaUser?> GetAsync(int id, CancellationToken ct = default) =>
        _db.Users.AsNoTracking()
            .Include(u => u.Roles).ThenInclude(r => r.Role)
            .Include(u => u.Permissions).ThenInclude(p => p.Permission)
            .FirstOrDefaultAsync(u => u.Id == id, ct);

    public async Task<SaUser> CreateAsync(AccessSnapshot actor, UserInput input, CancellationToken ct = default)
    {
        var userName = Rules.RequireText(input.UserName, "User name", 190);
        var normalized = SaUser.Normalize(userName);
        if (await _db.Users.AnyAsync(u => u.NormalizedUserName == normalized, ct))
        {
            throw new SuperAdminValidationException($"The user name '{userName}' is already taken.");
        }

        PasswordPolicy.Validate(input.Password, _options.CurrentValue.Auth);
        var roleIds = await ExistingRoleIdsAsync(input.RoleIds, ct);
        var permissionIds = await ExistingPermissionIdsAsync(input.PermissionIds, ct);
        await Rules.EnsureCanGrantAsync(_db, actor, roleIds, permissionIds, ct);

        var user = new SaUser
        {
            UserName = userName,
            NormalizedUserName = normalized,
            DisplayName = Rules.RequireText(input.DisplayName, "Name", 100),
            Email = Rules.OptionalText(input.Email, "Email", 256),
            AvatarUrl = Rules.OptionalText(input.AvatarUrl, "Avatar URL", 500),
            IsActive = input.IsActive,
            MustChangePassword = input.MustChangePassword,
        };
        user.PasswordHash = _hasher.HashPassword(user, input.Password!);
        user.Roles.AddRange(roleIds.Select(id => new SaUserRole { RoleId = id }));
        user.Permissions.AddRange(permissionIds.Select(id => new SaUserPermission { PermissionId = id }));

        _db.Users.Add(user);
        await _db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
        return user;
    }

    public async Task UpdateAsync(AccessSnapshot actor, int id, UserInput input, CancellationToken ct = default)
    {
        var user = await _db.Users
            .Include(u => u.Roles)
            .Include(u => u.Permissions)
            .FirstOrDefaultAsync(u => u.Id == id, ct)
            ?? throw new SuperAdminValidationException("User not found.");

        var superRoleIds = await Rules.SuperAdminRoleIdsAsync(_db, ct);
        var wasSuperAdmin = user.IsActive && user.Roles.Any(r => superRoleIds.Contains(r.RoleId));
        if (user.Roles.Any(r => superRoleIds.Contains(r.RoleId)) && !actor.IsSuperAdmin)
        {
            throw new SuperAdminValidationException("Only super administrators can change a super administrator account.");
        }

        if (actor.UserId == id && !input.IsActive)
        {
            throw new SuperAdminValidationException("You cannot deactivate your own account.");
        }

        var userName = Rules.RequireText(input.UserName, "User name", 190);
        var normalized = SaUser.Normalize(userName);
        if (await _db.Users.AnyAsync(u => u.NormalizedUserName == normalized && u.Id != id, ct))
        {
            throw new SuperAdminValidationException($"The user name '{userName}' is already taken.");
        }

        var roleIds = await ExistingRoleIdsAsync(input.RoleIds, ct);
        var permissionIds = await ExistingPermissionIdsAsync(input.PermissionIds, ct);
        var currentRoles = user.Roles.Select(r => r.RoleId).ToHashSet();
        var currentPermissions = user.Permissions.Select(p => p.PermissionId).ToHashSet();
        await Rules.EnsureCanGrantAsync(
            _db, actor, roleIds.Where(r => !currentRoles.Contains(r)), permissionIds.Where(p => !currentPermissions.Contains(p)), ct);

        var willBeSuperAdmin = input.IsActive && roleIds.Any(superRoleIds.Contains);
        if (wasSuperAdmin && !willBeSuperAdmin && await Rules.CountActiveSuperAdminsAsync(_db, id, null, ct) == 0)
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

        if (!string.IsNullOrEmpty(input.Password))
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
        user.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
    }

    public async Task DeleteAsync(AccessSnapshot actor, int id, CancellationToken ct = default)
    {
        if (actor.UserId == id)
        {
            throw new SuperAdminValidationException("You cannot delete your own account.");
        }

        var user = await _db.Users.Include(u => u.Roles).FirstOrDefaultAsync(u => u.Id == id, ct)
                   ?? throw new SuperAdminValidationException("User not found.");

        var superRoleIds = await Rules.SuperAdminRoleIdsAsync(_db, ct);
        if (user.Roles.Any(r => superRoleIds.Contains(r.RoleId)))
        {
            if (!actor.IsSuperAdmin)
            {
                throw new SuperAdminValidationException("Only super administrators can delete a super administrator account.");
            }

            if (user.IsActive && await Rules.CountActiveSuperAdminsAsync(_db, id, null, ct) == 0)
            {
                throw new SuperAdminValidationException("This is the last active super administrator. Keep at least one.");
            }
        }

        _db.Users.Remove(user);
        await _db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
    }

    public async Task UnlockAsync(AccessSnapshot actor, int id, CancellationToken ct = default)
    {
        var user = await LoadForAdminActionAsync(actor, id, ct);
        user.LockoutEnd = null;
        user.AccessFailedCount = 0;
        user.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Signs the user out of every session.</summary>
    public async Task ForceLogoutAsync(AccessSnapshot actor, int id, CancellationToken ct = default)
    {
        var user = await LoadForAdminActionAsync(actor, id, ct);
        user.SecurityStamp = Stamp.New();
        user.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
    }

    /// <summary>Updates name, email and avatar of the signed-in user.</summary>
    public async Task UpdateProfileAsync(AccessSnapshot actor, ProfileInput input, CancellationToken ct = default)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == actor.UserId, ct)
                   ?? throw new SuperAdminValidationException("User not found.");
        user.DisplayName = Rules.RequireText(input.DisplayName, "Name", 100);
        user.Email = Rules.OptionalText(input.Email, "Email", 256);
        user.AvatarUrl = Rules.OptionalText(input.AvatarUrl, "Avatar URL", 500);
        user.ConcurrencyStamp = Stamp.New();
        user.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
    }

    private async Task<SaUser> LoadForAdminActionAsync(AccessSnapshot actor, int id, CancellationToken ct)
    {
        var user = await _db.Users.Include(u => u.Roles).FirstOrDefaultAsync(u => u.Id == id, ct)
                   ?? throw new SuperAdminValidationException("User not found.");
        var superRoleIds = await Rules.SuperAdminRoleIdsAsync(_db, ct);
        if (!actor.IsSuperAdmin && user.Roles.Any(r => superRoleIds.Contains(r.RoleId)))
        {
            throw new SuperAdminValidationException("Only super administrators can change a super administrator account.");
        }

        return user;
    }

    private async Task<List<int>> ExistingRoleIdsAsync(IEnumerable<int>? ids, CancellationToken ct)
    {
        var list = ids?.Distinct().ToList() ?? new List<int>();
        return list.Count == 0 ? list : await _db.Roles.Where(r => list.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);
    }

    private async Task<List<int>> ExistingPermissionIdsAsync(IEnumerable<int>? ids, CancellationToken ct)
    {
        var list = ids?.Distinct().ToList() ?? new List<int>();
        return list.Count == 0 ? list : await _db.Permissions.Where(p => list.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct);
    }
}
