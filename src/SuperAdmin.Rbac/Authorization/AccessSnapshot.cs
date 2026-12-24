using System.Collections.Frozen;

namespace SuperAdmin.Rbac.Authorization;

/// <summary>
/// Everything needed to authorize one user, loaded once and cached per RBAC version.
/// Permissions are never stored in the cookie.
/// </summary>
public sealed class AccessSnapshot
{
    public required int UserId { get; init; }
    public required string UserName { get; init; }
    public required string DisplayName { get; init; }
    public string? AvatarUrl { get; init; }
    public string? Email { get; init; }
    public required bool IsActive { get; init; }
    public required bool MustChangePassword { get; init; }
    public required string SecurityStamp { get; init; }

    /// <summary>The user has set up an authenticator app (see <c>Auth:TwoFactor</c>).</summary>
    public bool TwoFactorEnabled { get; init; }

    /// <summary>Host-defined extra fields of the user (see <c>SaUser.Attributes</c>).</summary>
    public IReadOnlyDictionary<string, string> Attributes { get; init; } = new Dictionary<string, string>();

    /// <summary>Member of at least one role with <c>IsSuperAdmin = true</c>.</summary>
    public required bool IsSuperAdmin { get; init; }

    /// <summary>Holds the <c>*</c> permission.</summary>
    public required bool HasWildcard { get; init; }

    public required FrozenSet<int> RoleIds { get; init; }
    public required FrozenSet<string> RoleSlugs { get; init; }

    /// <summary>The highest level of the user's own roles (see <c>SaRole.Level</c>). A super administrator ranks above every level.</summary>
    public int Level { get; init; }

    /// <summary>The user above this one in the user hierarchy.</summary>
    public int? ParentId { get; init; }

    /// <summary>
    /// The owners whose rows this user reaches while the user hierarchy is on: the user and, with "Inherit list rows", the users below.
    /// Null means every row: for super administrators, and while the hierarchy is off.
    /// </summary>
    public FrozenSet<int>? RowOwnerIds { get; init; }

    /// <summary>The roles of the users below, which show their menu items. They are not roles of this user.</summary>
    internal FrozenSet<int> InheritedRoleIds { get; init; } = FrozenSet<int>.Empty;

    /// <summary>The user's own value of "Limit users page".</summary>
    internal bool? LimitUsers { get; init; }

    /// <summary>Direct permissions, permissions of all roles, and with the user hierarchy those of the users below.</summary>
    public required FrozenSet<int> PermissionIds { get; init; }

    public required FrozenSet<string> PermissionSlugs { get; init; }
    public required string Version { get; init; }

    /// <summary>Unrestricted actor for code that calls management services outside an HTTP request (seeding, jobs).</summary>
    public static AccessSnapshot System { get; } = new()
    {
        UserId = 0,
        UserName = "system",
        DisplayName = "System",
        IsActive = true,
        MustChangePassword = false,
        SecurityStamp = "",
        IsSuperAdmin = true,
        HasWildcard = true,
        RoleIds = FrozenSet<int>.Empty,
        RoleSlugs = FrozenSet<string>.Empty,
        PermissionIds = FrozenSet<int>.Empty,
        PermissionSlugs = FrozenSet<string>.Empty,
        Version = "",
    };
}

/// <summary>Pure authorization rules. No I/O.</summary>
public static class AccessEvaluator
{
    public static bool CanAccessUrl(AccessSnapshot user, CompiledRuleSet rules, string method, string path)
    {
        if (!user.IsActive)
        {
            return false;
        }

        if (user.IsSuperAdmin || user.HasWildcard)
        {
            return true;
        }

        var normalized = PathNormalizer.Normalize(path);
        foreach (var rule in rules.Rules)
        {
            if (user.PermissionIds.Contains(rule.PermissionId) && rule.IsMatch(method, normalized))
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasPermission(AccessSnapshot user, string permission) =>
        user.IsActive && (user.IsSuperAdmin || user.HasWildcard || user.PermissionSlugs.Contains(permission));

    public static bool IsInAnyRole(AccessSnapshot user, IEnumerable<string> roleSlugs) =>
        user.IsActive && (user.IsSuperAdmin || roleSlugs.Any(user.RoleSlugs.Contains));
}
