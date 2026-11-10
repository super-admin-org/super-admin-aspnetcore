using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;
using SuperAdmin.Rbac.Authorization;

namespace SuperAdmin.Rbac.UI.Pages;

/// <summary>Base class of the admin panel pages.</summary>
public abstract class SuperAdminPageModel : PageModel
{
    /// <summary>The signed-in admin user. The guard guarantees one on protected pages.</summary>
    protected async Task<AccessSnapshot> GetActorAsync() =>
        await HttpContext.RequestServices.GetRequiredService<ICurrentAdmin>().GetAsync(HttpContext.RequestAborted)
        ?? throw new InvalidOperationException("No signed-in admin user.");

    protected void FlashSuccess(string message) => TempData[SuperAdminDefaults.FlashSuccess] = message;

    protected void FlashError(string message) => TempData[SuperAdminDefaults.FlashError] = message;
}

/// <summary>Paging links that keep the current query string.</summary>
public sealed record PagerModel(int Page, int TotalPages)
{
    public string Link(HttpRequest request, int page)
    {
        var query = request.Query
            .Where(q => !q.Key.Equals("page", StringComparison.OrdinalIgnoreCase))
            .Select(q => Uri.EscapeDataString(q.Key) + "=" + Uri.EscapeDataString(q.Value.ToString()))
            .Append("page=" + Math.Clamp(page, 1, Math.Max(1, TotalPages)));
        return request.PathBase + request.Path + "?" + string.Join("&", query);
    }
}
