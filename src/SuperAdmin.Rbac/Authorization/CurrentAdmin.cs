using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;

namespace SuperAdmin.Rbac.Authorization;

/// <summary>Authorization helpers for the admin user of the current request. Scoped service.</summary>
public interface ICurrentAdmin
{
    /// <summary>Snapshot of the signed-in admin user, or null when nobody (valid) is signed in.</summary>
    Task<AccessSnapshot?> GetAsync(CancellationToken ct = default);

    Task<bool> IsSignedInAsync();

    /// <summary>True if the user holds the permission slug (super admins and <c>*</c> holders always do).</summary>
    Task<bool> CanAsync(string permission);

    /// <summary>True if the user may call <paramref name="method"/> <paramref name="path"/> according to URL rules.</summary>
    Task<bool> CanAccessUrlAsync(string path, string method = "GET");

    Task<bool> IsInRoleAsync(params string[] roleSlugs);
}

internal sealed class CurrentAdmin : ICurrentAdmin
{
    private readonly IHttpContextAccessor _accessor;
    private readonly IAccessService _access;
    private AccessSnapshot? _snapshot;
    private bool _resolved;

    public CurrentAdmin(IHttpContextAccessor accessor, IAccessService access)
    {
        _accessor = accessor;
        _access = access;
    }

    public async Task<AccessSnapshot?> GetAsync(CancellationToken ct = default)
    {
        if (_resolved)
        {
            return _snapshot;
        }

        var http = _accessor.HttpContext;
        if (http is null)
        {
            _resolved = true;
            return null;
        }

        if (http.Items.TryGetValue(SuperAdminDefaults.SnapshotItemKey, out var item) && item is AccessSnapshot fromGuard)
        {
            _snapshot = fromGuard;
            _resolved = true;
            return _snapshot;
        }

        var principal = http.User;
        var hasIdentity = principal?.Identities.Any(i =>
            i.IsAuthenticated && i.AuthenticationType == SuperAdminDefaults.Scheme) == true;
        if (!hasIdentity)
        {
            var result = await http.AuthenticateAsync(SuperAdminDefaults.Scheme);
            principal = result.Succeeded ? result.Principal : null;
        }

        _snapshot = await _access.ResolveAsync(principal, ct);
        _resolved = true;
        return _snapshot;
    }

    public async Task<bool> IsSignedInAsync() => await GetAsync() is not null;

    public async Task<bool> CanAsync(string permission) =>
        await GetAsync() is { } user && _access.HasPermission(user, permission);

    public async Task<bool> CanAccessUrlAsync(string path, string method = "GET") =>
        await GetAsync() is { } user && await _access.CanAccessUrlAsync(user, method, path);

    public async Task<bool> IsInRoleAsync(params string[] roleSlugs) =>
        await GetAsync() is { } user && _access.IsInAnyRole(user, roleSlugs);
}
