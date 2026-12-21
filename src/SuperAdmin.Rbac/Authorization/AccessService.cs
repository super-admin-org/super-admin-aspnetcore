using System.Security.Claims;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Caching;

namespace SuperAdmin.Rbac.Authorization;

/// <summary>Loads cached access data and answers authorization questions.</summary>
public interface IAccessService
{
    /// <summary>Cached snapshot of a user, or null when the user does not exist.</summary>
    Task<AccessSnapshot?> GetSnapshotAsync(int userId, CancellationToken ct = default);

    /// <summary>All permission route rules, compiled.</summary>
    Task<CompiledRuleSet> GetRulesAsync(CancellationToken ct = default);

    Task<bool> CanAccessUrlAsync(AccessSnapshot user, string method, string path, CancellationToken ct = default);

    bool HasPermission(AccessSnapshot user, string permission);

    bool IsInAnyRole(AccessSnapshot user, params string[] roleSlugs);

    /// <summary>
    /// Resolves the snapshot for a principal signed in with the SuperAdmin scheme.
    /// Returns null if the user is missing, inactive, or the security stamp no longer matches, and when two-factor
    /// sign-in is on for the user but the session was started without a code (for example before <c>Auth:TwoFactor</c> was turned on).
    /// </summary>
    Task<AccessSnapshot?> ResolveAsync(ClaimsPrincipal? principal, CancellationToken ct = default);
}

internal sealed class AccessService : IAccessService
{
    private readonly RbacCache _cache;
    private readonly IOptionsMonitor<SuperAdminOptions> _options;

    public AccessService(RbacCache cache, IOptionsMonitor<SuperAdminOptions> options)
    {
        _cache = cache;
        _options = options;
    }

    public Task<AccessSnapshot?> GetSnapshotAsync(int userId, CancellationToken ct = default) => _cache.GetUserAsync(userId, ct);

    public Task<CompiledRuleSet> GetRulesAsync(CancellationToken ct = default) => _cache.GetRulesAsync(ct);

    public async Task<bool> CanAccessUrlAsync(AccessSnapshot user, string method, string path, CancellationToken ct = default)
    {
        if (user.IsSuperAdmin || user.HasWildcard)
        {
            return user.IsActive;
        }

        var rules = await _cache.GetRulesAsync(ct);
        return AccessEvaluator.CanAccessUrl(user, rules, method, path);
    }

    public bool HasPermission(AccessSnapshot user, string permission) => AccessEvaluator.HasPermission(user, permission);

    public bool IsInAnyRole(AccessSnapshot user, params string[] roleSlugs) => AccessEvaluator.IsInAnyRole(user, roleSlugs);

    public async Task<AccessSnapshot?> ResolveAsync(ClaimsPrincipal? principal, CancellationToken ct = default)
    {
        var identity = principal?.Identities.FirstOrDefault(i =>
            i.IsAuthenticated && string.Equals(i.AuthenticationType, SuperAdminDefaults.Scheme, StringComparison.Ordinal));
        if (identity is null)
        {
            return null;
        }

        if (!int.TryParse(identity.FindFirst(SuperAdminClaims.UserId)?.Value, out var userId))
        {
            return null;
        }

        var snapshot = await _cache.GetUserAsync(userId, ct);
        if (snapshot is null || !snapshot.IsActive)
        {
            return null;
        }

        var stamp = identity.FindFirst(SuperAdminClaims.SecurityStamp)?.Value;
        if (!string.Equals(stamp, snapshot.SecurityStamp, StringComparison.Ordinal))
        {
            return null;
        }

        if (snapshot.TwoFactorEnabled
            && _options.CurrentValue.Auth.TwoFactor != TwoFactorMode.Off
            && !identity.HasClaim(SuperAdminClaims.TwoFactor, "1"))
        {
            return null;
        }

        return snapshot;
    }
}
