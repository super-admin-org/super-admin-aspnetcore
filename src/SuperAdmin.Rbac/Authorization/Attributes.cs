using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace SuperAdmin.Rbac.Authorization;

/// <summary>Requires the signed-in admin user to hold a permission slug (on top of the URL rule).</summary>
/// <example><c>[HasPermission("posts.publish")]</c></example>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class HasPermissionAttribute : AuthorizeAttribute, IAuthorizationRequirementData
{
    public HasPermissionAttribute(string permission)
    {
        Permission = permission;
        AuthenticationSchemes = SuperAdminDefaults.Scheme;
    }

    public string Permission { get; }

    public IEnumerable<IAuthorizationRequirement> GetRequirements()
    {
        yield return new PermissionRequirement(Permission);
    }
}

/// <summary>Allows only members of at least one of the given roles (slugs). Super admins always pass.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class AllowRolesAttribute : AuthorizeAttribute, IAuthorizationRequirementData
{
    public AllowRolesAttribute(params string[] roles)
    {
        AllowedRoles = roles;
        AuthenticationSchemes = SuperAdminDefaults.Scheme;
    }

    public IReadOnlyList<string> AllowedRoles { get; }

    public IEnumerable<IAuthorizationRequirement> GetRequirements()
    {
        yield return new RolesRequirement(AllowedRoles, deny: false);
    }
}

/// <summary>Denies members of any of the given roles (slugs). Super admins always pass.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class DenyRolesAttribute : AuthorizeAttribute, IAuthorizationRequirementData
{
    public DenyRolesAttribute(params string[] roles)
    {
        DeniedRoles = roles;
        AuthenticationSchemes = SuperAdminDefaults.Scheme;
    }

    public IReadOnlyList<string> DeniedRoles { get; }

    public IEnumerable<IAuthorizationRequirement> GetRequirements()
    {
        yield return new RolesRequirement(DeniedRoles, deny: true);
    }
}

/// <summary>
/// The URL guard does not check permission rules for this endpoint:
/// any signed-in, active admin user may call it (for example a profile page).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true)]
public sealed class SkipUrlPermissionAttribute : Attribute
{
}

public sealed class PermissionRequirement : IAuthorizationRequirement
{
    public PermissionRequirement(string permission) => Permission = permission;
    public string Permission { get; }
}

public sealed class RolesRequirement : IAuthorizationRequirement
{
    public RolesRequirement(IReadOnlyList<string> roles, bool deny)
    {
        Roles = roles;
        Deny = deny;
    }

    public IReadOnlyList<string> Roles { get; }
    public bool Deny { get; }
}

/// <summary>Handles <see cref="PermissionRequirement"/> and <see cref="RolesRequirement"/>.</summary>
internal sealed class SuperAdminAuthorizationHandler : IAuthorizationHandler
{
    private readonly IAccessService _access;

    public SuperAdminAuthorizationHandler(IAccessService access) => _access = access;

    public async Task HandleAsync(AuthorizationHandlerContext context)
    {
        var pending = context.PendingRequirements
            .Where(r => r is PermissionRequirement or RolesRequirement)
            .ToList();
        if (pending.Count == 0)
        {
            return;
        }

        AccessSnapshot? user = null;
        if (context.Resource is HttpContext http
            && http.Items.TryGetValue(SuperAdminDefaults.SnapshotItemKey, out var item)
            && item is AccessSnapshot fromGuard)
        {
            user = fromGuard;
        }

        user ??= await _access.ResolveAsync(context.User);
        if (user is null)
        {
            return;
        }

        foreach (var requirement in pending)
        {
            var ok = requirement switch
            {
                PermissionRequirement p => _access.HasPermission(user, p.Permission),
                RolesRequirement { Deny: false } r => _access.IsInAnyRole(user, r.Roles.ToArray()),
                RolesRequirement { Deny: true } r => user.IsSuperAdmin || !r.Roles.Any(user.RoleSlugs.Contains),
                _ => false,
            };

            if (ok)
            {
                context.Succeed(requirement);
            }
        }
    }
}
