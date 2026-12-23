using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SuperAdmin.Rbac.Settings;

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
/// Requires the admin user to be allowed to open the current URL according to permission URL rules.
/// Works on MVC, Razor Pages and Minimal API endpoints, and on Blazor pages: <c>AuthorizeRouteView</c>
/// evaluates it on every in-circuit navigation, where the URL guard middleware does not run.
/// Same as <c>[Authorize(Policy = SuperAdminDefaults.UrlPolicy)]</c>.
/// </summary>
/// <example><c>@attribute [HasUrlPermission]</c> in a Blazor page.</example>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true)]
public sealed class HasUrlPermissionAttribute : AuthorizeAttribute
{
    public HasUrlPermissionAttribute()
    {
        // No AuthenticationSchemes: Blazor rejects [Authorize] data that names a scheme. On HTTP endpoints the
        // handler authenticates the SuperAdmin cookie itself when it is not the default scheme.
        Policy = SuperAdminDefaults.UrlPolicy;
    }
}

/// <summary>An explicit request to check with the <see cref="SuperAdminDefaults.UrlPolicy"/> policy.</summary>
/// <example><c>await authorization.AuthorizeAsync(user, new UrlResource("POST", "/admin/posts/1/delete"), SuperAdminDefaults.UrlPolicy)</c></example>
public sealed record UrlResource(string Method, string Path);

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

/// <summary>
/// The user may call the request URL. The resource decides which URL: <see cref="HttpContext"/> (request method and path),
/// Blazor <see cref="RouteData"/> (current location, GET), <see cref="UrlResource"/>, or a path string (GET).
/// </summary>
public sealed class UrlPermissionRequirement : IAuthorizationRequirement
{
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

/// <summary>Handles <see cref="PermissionRequirement"/>, <see cref="RolesRequirement"/> and <see cref="UrlPermissionRequirement"/>.</summary>
internal sealed class SuperAdminAuthorizationHandler : IAuthorizationHandler
{
    private readonly IAccessService _access;
    private readonly SuperAdminRequestClassifier _classifier;
    private readonly IPanelSettings _settings;
    private readonly IServiceProvider _services;

    public SuperAdminAuthorizationHandler(
        IAccessService access, SuperAdminRequestClassifier classifier, IPanelSettings settings, IServiceProvider services)
    {
        _settings = settings;
        _access = access;
        _classifier = classifier;
        _services = services;
    }

    public async Task HandleAsync(AuthorizationHandlerContext context)
    {
        var pending = context.PendingRequirements
            .Where(r => r is PermissionRequirement or RolesRequirement or UrlPermissionRequirement)
            .ToList();
        if (pending.Count == 0)
        {
            return;
        }

        var user = await ResolveUserAsync(context);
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
                UrlPermissionRequirement => await CanAccessResourceUrlAsync(user, context.Resource),
                _ => false,
            };

            if (ok)
            {
                context.Succeed(requirement);
            }
        }
    }

    private async Task<AccessSnapshot?> ResolveUserAsync(AuthorizationHandlerContext context)
    {
        if (context.Resource is HttpContext http)
        {
            if (http.Items.TryGetValue(SuperAdminDefaults.SnapshotItemKey, out var item) && item is AccessSnapshot fromGuard)
            {
                return fromGuard;
            }

            if (await _access.ResolveAsync(context.User) is { } fromUser)
            {
                return fromUser;
            }

            // Outside the guarded area the SuperAdmin cookie may not be the default scheme.
            var result = await http.AuthenticateAsync(SuperAdminDefaults.Scheme);
            return result.Succeeded ? await _access.ResolveAsync(result.Principal) : null;
        }

        return await _access.ResolveAsync(context.User);
    }

    private async Task<bool> CanAccessResourceUrlAsync(AccessSnapshot user, object? resource)
    {
        var (method, path) = resource switch
        {
            HttpContext http => (http.Request.Method, http.Request.Path.Value ?? "/"),
            UrlResource url => (url.Method, url.Path),
            string text => ("GET", text),
            _ => ("GET", CurrentBlazorPath()),
        };

        if (path is null)
        {
            return false;
        }

        var normalized = PathNormalizer.Normalize(path.Split('?', '#')[0]);
        if (user.MustChangePassword && !_classifier.IsPasswordChangeAllowedPath(normalized))
        {
            return false;
        }

        if ((await _settings.GetAsync()).RequiresTwoFactorSetup(user) && !_classifier.IsTwoFactorSetupAllowedPath(normalized))
        {
            return false;
        }

        return await _access.CanAccessUrlAsync(user, method, normalized);
    }

    /// <summary>App-relative path of the current Blazor location (RouteData does not carry the URL).</summary>
    private string? CurrentBlazorPath()
    {
        var navigation = _services.GetService<NavigationManager>();
        if (navigation is null)
        {
            return null;
        }

        try
        {
            return "/" + navigation.ToBaseRelativePath(navigation.Uri);
        }
        catch (InvalidOperationException)
        {
            // NavigationManager is not initialized outside a Blazor render.
            return null;
        }
    }
}
