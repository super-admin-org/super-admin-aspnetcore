using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SuperAdmin.Rbac.Authorization;

namespace SuperAdmin.Panel.Internal;

/// <summary>
/// The check of every page of the panel: a signed-in admin, a permission for the path and the method, and the antiforgery token of a
/// sent form. The guard of SuperAdmin.Rbac checks first; this one stands on its own when an application narrows that guard.
/// </summary>
internal static class PanelGuard
{
    // The names that the layout of SuperAdmin.Rbac reads.
    public const string FlashSuccess = "SuperAdmin.Flash.Success";
    public const string FlashError = "SuperAdmin.Flash.Error";

    public static RequestDelegate Guarded(Func<PanelContext, Task> run, bool keepsHistory = true) => async http =>
    {
        var current = http.RequestServices.GetRequiredService<ICurrentAdmin>();
        var user = await current.GetAsync(http.RequestAborted);
        if (user is null || !await current.CanAccessUrlAsync(http.Request.Path, http.Request.Method))
        {
            http.Response.StatusCode = user is null ? StatusCodes.Status401Unauthorized : StatusCodes.Status403Forbidden;
            return;
        }

        if (HttpMethods.IsPost(http.Request.Method) && !await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http))
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            await http.Response.WriteAsync("This page is out of date. Go back, load it again and send the form again.", http.RequestAborted);
            return;
        }

        await run(new PanelContext(http, user) { KeepsHistory = keepsHistory });
    };

    /// <summary>The path with the application's base path when the admin may open it with the method, or null.</summary>
    public static async Task<string?> UrlIfAllowedAsync(PanelContext context, string path, string method = "GET") =>
        await context.Get<ICurrentAdmin>().CanAccessUrlAsync(path, method) ? (context.Http.Request.PathBase.Value ?? "") + path : null;

    public static async Task NotFoundAsync(PanelContext context, string message)
    {
        context.Http.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Http.Response.WriteAsync(message, context.Cancelled);
    }
}

/// <summary>A page of the panel that is markup made in C#: a detail page, a tree, a page of widgets, a form page.</summary>
internal sealed class PageView
{
    public const string View = "/Views/SuperAdminPanel/Page.cshtml";

    public required string Title { get; init; }

    public string? Description { get; init; }

    /// <summary>The buttons beside the title.</summary>
    public string? Actions { get; init; }

    public required string Html { get; init; }
}
