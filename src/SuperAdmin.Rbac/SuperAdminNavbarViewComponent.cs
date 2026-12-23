using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.Extensions.Logging;

namespace SuperAdmin.Rbac;

/// <summary>
/// The content that <see cref="ISuperAdminNavbar"/> services add to the top bar:
/// <c>@await Component.InvokeAsync("SuperAdminNavbar", new { side = "left" })</c>, or <c>"right"</c>. The admin layout has both.
/// </summary>
[ViewComponent(Name = "SuperAdminNavbar")]
public sealed class SuperAdminNavbarViewComponent : ViewComponent
{
    private static readonly object Key = new();

    private readonly IEnumerable<ISuperAdminNavbar> _navbars;
    private readonly ILogger<SuperAdminNavbarViewComponent> _log;

    public SuperAdminNavbarViewComponent(IEnumerable<ISuperAdminNavbar> navbars, ILogger<SuperAdminNavbarViewComponent> log)
    {
        _navbars = navbars;
        _log = log;
    }

    public async Task<IViewComponentResult> InvokeAsync(string side)
    {
        // The left and the right side come from one call of each service.
        if (HttpContext.Items[Key] is not List<(IHtmlContent? Left, IHtmlContent? Right)> parts)
        {
            parts = new List<(IHtmlContent?, IHtmlContent?)>();
            foreach (var navbar in _navbars)
            {
                try
                {
                    parts.Add(await navbar.RenderAsync(HttpContext));
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    _log.LogError(error, "The top bar content of {Navbar} failed, so the page shows it without.", navbar.GetType().Name);
                }
            }

            HttpContext.Items[Key] = parts;
        }

        var content = new HtmlContentBuilder();
        foreach (var (left, right) in parts)
        {
            if ((side == "left" ? left : right) is { } html)
            {
                content.AppendHtml(html);
            }
        }

        return new HtmlContentViewComponentResult(content);
    }
}
