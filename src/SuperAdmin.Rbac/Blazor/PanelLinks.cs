using Microsoft.AspNetCore.Components;

namespace SuperAdmin.Rbac.Blazor;

internal static class PanelLinks
{
    /// <summary>
    /// Root-relative link for an app-relative path: "/admin/sync" becomes "/admin/sync", or "/base/admin/sync" under a path base.
    /// Same form as the Razor menu (<c>Url.Content("~" + path)</c>). Never absolute, so the scheme and host
    /// stay the browser's own behind a TLS-terminating proxy.
    /// </summary>
    public static string For(NavigationManager navigation, string appPath) =>
        new Uri(navigation.BaseUri).AbsolutePath.TrimEnd('/') + "/" + appPath.TrimStart('/');
}
