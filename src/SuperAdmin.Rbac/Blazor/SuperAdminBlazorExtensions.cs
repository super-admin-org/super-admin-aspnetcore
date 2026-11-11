using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SuperAdmin.Rbac.Blazor;

namespace Microsoft.Extensions.DependencyInjection;

public static class SuperAdminBlazorServiceCollectionExtensions
{
    /// <summary>
    /// Blazor Server support. Call after <c>AddSuperAdmin(...)</c>. Registers:
    /// <list type="bullet">
    /// <item>a revalidating <see cref="AuthenticationStateProvider"/> that ends open circuits of deactivated or force-logged-out users,</item>
    /// <item>the cascading authentication state used by <c>AuthorizeRouteView</c>, <c>AuthorizeView</c>, <c>&lt;SaCan&gt;</c> and <c>&lt;SuperAdminMenu /&gt;</c>,</item>
    /// <item>a circuit-aware <c>ICurrentAdmin</c>.</item>
    /// </list>
    /// Also set <c>SuperAdmin:Auth:SetDefaultScheme = true</c> (unless the host signs users in with another default scheme),
    /// so the Blazor hub connection carries the admin user.
    /// </summary>
    public static IServiceCollection AddSuperAdminBlazor(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddCascadingAuthenticationState();
        services.TryAddScoped<SuperAdminAuthenticationStateProvider>();
        services.RemoveAll<AuthenticationStateProvider>();
        services.AddScoped<AuthenticationStateProvider>(sp => sp.GetRequiredService<SuperAdminAuthenticationStateProvider>());
        return services;
    }
}
