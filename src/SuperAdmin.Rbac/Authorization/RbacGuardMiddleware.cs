using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.Authorization;

/// <summary>
/// Enforces login and URL permissions for every request inside the protected scope,
/// whatever attributes the endpoint has. Must run after routing (to read endpoint metadata).
/// </summary>
internal sealed class RbacGuardMiddleware
{
    private readonly RequestDelegate _next;
    private readonly SuperAdminRequestClassifier _classifier;

    public RbacGuardMiddleware(RequestDelegate next, SuperAdminRequestClassifier classifier)
    {
        _next = next;
        _classifier = classifier;
    }

    public async Task InvokeAsync(HttpContext context, IAccessService access, IPanelSettings settings)
    {
        var path = PathNormalizer.Normalize(context.Request.Path);
        var endpoint = context.GetEndpoint();

        // 1. Outside the protected scope, anonymous path or [AllowAnonymous] endpoint.
        if (!_classifier.IsInScope(path)
            || _classifier.IsAnonymous(path, endpoint)
            || endpoint?.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            await _next(context);
            return;
        }

        // 2. Must be signed in with the SuperAdmin cookie.
        var auth = await context.AuthenticateAsync(SuperAdminDefaults.Scheme);
        if (!auth.Succeeded || auth.Principal is null)
        {
            await context.ChallengeAsync(SuperAdminDefaults.Scheme);
            return;
        }

        // 3. User must still exist, be active and have the same security stamp.
        var snapshot = await access.ResolveAsync(auth.Principal, context.RequestAborted);
        if (snapshot is null)
        {
            await context.SignOutAsync(SuperAdminDefaults.Scheme);
            await context.ChallengeAsync(SuperAdminDefaults.Scheme);
            return;
        }

        context.User = auth.Principal;
        context.Items[SuperAdminDefaults.SnapshotItemKey] = snapshot;

        // 4. Forced password change blocks everything except the password page and logout.
        if (snapshot.MustChangePassword && !_classifier.IsPasswordChangeAllowedPath(path))
        {
            if (_classifier.IsApi(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { title = "Password change required.", status = 403 });
                return;
            }

            context.Response.Redirect(context.Request.PathBase + _classifier.Paths.ChangePassword);
            return;
        }

        // 5. Two-factor sign-in is required: a user without an authenticator app sets one up first.
        //    Reading the settings on every request also keeps IPanelSettings.Current up to date.
        if ((await settings.GetAsync(context.RequestAborted)).RequiresTwoFactorSetup(snapshot) && !_classifier.IsTwoFactorSetupAllowedPath(path))
        {
            if (_classifier.IsApi(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { title = "Two-factor setup required.", status = 403 });
                return;
            }

            context.Response.Redirect(context.Request.PathBase + _classifier.Paths.TwoFactorSetup);
            return;
        }

        // 6. Endpoint opted out of URL rules, static asset or Blazor framework request: any signed-in admin user may call it.
        if (endpoint?.Metadata.GetMetadata<SkipUrlPermissionAttribute>() is not null
            || _classifier.IsAssetRequest(path, endpoint))
        {
            await _next(context);
            return;
        }

        // 7. URL rule check (super admins and holders of "*" always pass).
        if (!await access.CanAccessUrlAsync(snapshot, context.Request.Method, path, context.RequestAborted))
        {
            await context.ForbidAsync(SuperAdminDefaults.Scheme);
            return;
        }

        await _next(context);
    }
}
