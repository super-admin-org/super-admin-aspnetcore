using System.Reflection;
using System.Security.Claims;

namespace SuperAdmin.Rbac;

/// <summary>Constant names used by the plugin.</summary>
public static class SuperAdminDefaults
{
    /// <summary>Authentication scheme (cookie) used by the admin panel.</summary>
    public const string Scheme = "SuperAdmin";

    /// <summary>
    /// Short-lived cookie between the password and the two-factor code. It proves only the password,
    /// so the guard never accepts it as a sign-in.
    /// </summary>
    public const string TwoFactorScheme = "SuperAdmin.TwoFactor";

    /// <summary>Razor Pages area that hosts the admin panel.</summary>
    public const string Area = "SuperAdmin";

    /// <summary>Absolute path of the admin layout. Host views can use it as their layout.</summary>
    public const string Layout = "/Areas/SuperAdmin/Pages/Shared/_AdminLayout.cshtml";

    /// <summary>Slug of the seeded super-admin role.</summary>
    public const string AdministratorRoleSlug = "administrator";

    /// <summary>
    /// Authorization policy that checks permission URL rules for the current request or Blazor location.
    /// Use <c>[HasUrlPermission]</c> or <c>[Authorize(Policy = SuperAdminDefaults.UrlPolicy)]</c>.
    /// </summary>
    public const string UrlPolicy = "sa:url";

    /// <summary>Slug that grants every permission and every URL.</summary>
    public const string WildcardPermission = "*";

    /// <summary>Home page of the package, linked in the footer.</summary>
    public const string Website = "https://super-admin.org/";

    /// <summary>Version of the package, such as <c>0.5.0</c>.</summary>
    public static string Version { get; } =
        (typeof(SuperAdminDefaults).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "").Split('+')[0];

    internal const string SnapshotItemKey = "SuperAdmin.Rbac.Snapshot";
    internal const string FlashSuccess = "SuperAdmin.Flash.Success";
    internal const string FlashError = "SuperAdmin.Flash.Error";
}

/// <summary>Claim types written to the admin authentication cookie.</summary>
public static class SuperAdminClaims
{
    public const string UserId = ClaimTypes.NameIdentifier;
    public const string UserName = ClaimTypes.Name;
    public const string SecurityStamp = "sa:stamp";

    /// <summary>Present (value <c>1</c>) when the session was started with a two-factor code.</summary>
    public const string TwoFactor = "sa:2fa";

    internal const string RememberMe = "sa:remember";
}
