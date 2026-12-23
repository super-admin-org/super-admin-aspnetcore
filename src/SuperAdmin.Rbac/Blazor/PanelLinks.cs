using Microsoft.AspNetCore.Components;
using SuperAdmin.Rbac.Authorization;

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

    /// <summary>App-relative path of the current page ("/admin/posts"), the form the menu URLs use.</summary>
    public static string CurrentPath(NavigationManager navigation)
    {
        var relative = navigation.ToBaseRelativePath(navigation.Uri);
        var end = relative.IndexOfAny(new[] { '?', '#' });
        return PathNormalizer.Normalize("/" + (end >= 0 ? relative[..end] : relative));
    }
}
