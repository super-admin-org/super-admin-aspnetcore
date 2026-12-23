using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;

namespace SuperAdmin.Rbac;

/// <summary>
/// Content of your own on the dashboard at <c>/admin</c>. Register one, and it replaces the cards of the built-in dashboard.
/// <c>SuperAdmin.Panel</c> registers one for <c>panel.Dashboard(...)</c>.
/// </summary>
public interface ISuperAdminDashboard
{
    /// <summary>The content of the dashboard, or null to show the built-in one.</summary>
    Task<IHtmlContent?> RenderAsync(HttpContext http);
}

/// <summary>
/// Content of your own in the top bar of every page of the panel. Register several, and each one adds its content.
/// <c>SuperAdmin.Panel</c> registers one for <c>panel.Navbar(...)</c>.
/// </summary>
public interface ISuperAdminNavbar
{
    /// <summary>
    /// The content beside the button of the side menu, and the content before the admin's name. Return null for none.
    /// A content that throws is left out and logged, so the page still opens.
    /// </summary>
    Task<(IHtmlContent? Left, IHtmlContent? Right)> RenderAsync(HttpContext http);
}
