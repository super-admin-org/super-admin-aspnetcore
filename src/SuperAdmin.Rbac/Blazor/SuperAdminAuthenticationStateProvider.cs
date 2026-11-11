using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authorization;

namespace SuperAdmin.Rbac.Blazor;

/// <summary>
/// Blazor Server authentication state for the SuperAdmin cookie. Every
/// <see cref="AuthOptions.RevalidationMinutes"/> it checks that the user still exists, is active and has the same
/// security stamp. Deactivating a user, "force logout" and password changes therefore also end open circuits.
/// Registered by <c>AddSuperAdminBlazor()</c>.
/// </summary>
public sealed class SuperAdminAuthenticationStateProvider : RevalidatingServerAuthenticationStateProvider, IHostEnvironmentAuthenticationStateProvider
{
    private readonly IAccessService _access;
    private readonly IOptionsMonitor<SuperAdminOptions> _options;

    public SuperAdminAuthenticationStateProvider(ILoggerFactory loggerFactory, IAccessService access, IOptionsMonitor<SuperAdminOptions> options)
        : base(loggerFactory)
    {
        _access = access;
        _options = options;
    }

    /// <summary>True once Blazor has supplied the authentication state (prerendering or an interactive circuit).</summary>
    public bool HasState { get; private set; }

    protected override TimeSpan RevalidationInterval =>
        TimeSpan.FromMinutes(Math.Max(0.1, _options.CurrentValue.Auth.RevalidationMinutes));

    protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken)
    {
        var user = authenticationState.User;
        var isAdmin = user.Identities.Any(i => i.IsAuthenticated && i.AuthenticationType == SuperAdminDefaults.Scheme);

        // Users signed in with another scheme of the host are not ours to revalidate.
        return !isAdmin || await _access.ResolveAsync(user, cancellationToken) is not null;
    }

    void IHostEnvironmentAuthenticationStateProvider.SetAuthenticationState(Task<AuthenticationState> authenticationStateTask)
    {
        HasState = true;
        SetAuthenticationState(authenticationStateTask);
    }
}
