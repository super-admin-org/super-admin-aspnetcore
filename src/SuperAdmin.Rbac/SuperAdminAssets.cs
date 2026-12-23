using System.Globalization;
using System.Net;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac;

/// <summary>
/// Paths of the panel's static files, relative to the app base (<c>&lt;base href&gt;</c> or <c>~/</c>).
/// The Razor layouts and the Blazor <c>&lt;SuperAdminHead /&gt;</c> / <c>&lt;SuperAdminScripts /&gt;</c> components load them.
/// </summary>
public static class SuperAdminAssets
{
    public const string Root = "_content/SuperAdmin.Rbac/";

    /// <summary>Bootstrap 5.3 with the super-admin theme and Font Awesome (<c>icon-*</c> classes).</summary>
    public const string ThemeStylesheet = Root + "super-admin/css/styles.css";

    /// <summary>Styles of the built-in pages (<c>sa-*</c> classes).</summary>
    public const string PanelStylesheet = Root + "superadmin.css";

    public const string BootstrapScript = Root + "bootstrap5/bootstrap.bundle.min.js";

    /// <summary>Sidebar toggle, menu search, confirmations, menu tree and page manuals. Delegated handlers, so it also works in Blazor.</summary>
    public const string PanelScript = Root + "superadmin.js";

    /// <summary>Applies <see cref="UiOptions.ColorMode"/> before first paint. Loaded in &lt;head&gt;.</summary>
    public const string ColorModeScript = Root + "color-mode.js";

    /// <summary>The <c>data-bs-theme</c> value for the &lt;html&gt; element, or null when a script decides (auto).</summary>
    public static string? ThemeAttribute(SuperAdminColorMode mode) => mode switch
    {
        SuperAdminColorMode.Dark => "dark",
        SuperAdminColorMode.Auto => null,
        _ => "light",
    };

    /// <summary>
    /// Logo HTML for the collapsed and the open sidebar. A name chosen on the Panel settings page replaces the package's
    /// default logo; a logo of the application's own stays.
    /// </summary>
    internal static (string Short, string Long) Logo(SuperAdminOptions o, PanelSettings settings)
    {
        if (!settings.HasOwnTitle)
        {
            return (o.LogoMini, o.Logo);
        }

        var initials = string.Concat(settings.Title
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(2)
            .Select(word => StringInfo.GetNextTextElement(word)));
        return (
            o.LogoMini == SuperAdminOptions.DefaultLogoMini ? $"<b>{WebUtility.HtmlEncode(initials.ToUpperInvariant())}</b>" : o.LogoMini,
            o.Logo == SuperAdminOptions.DefaultLogo ? $"<b>{WebUtility.HtmlEncode(settings.Title)}</b>" : o.Logo);
    }

    /// <summary>The <see cref="UiOptions.Stylesheets"/> entries with blanks removed and whitespace trimmed.</summary>
    internal static IEnumerable<string> ExtraStylesheets(UiOptions ui) =>
        ui.Stylesheets.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim());

    /// <summary>The <see cref="UiOptions.Scripts"/> entries with blanks removed and whitespace trimmed.</summary>
    internal static IEnumerable<string> ExtraScripts(UiOptions ui) =>
        ui.Scripts.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim());
}
