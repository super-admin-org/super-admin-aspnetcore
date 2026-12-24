using Microsoft.AspNetCore.Http;

namespace SuperAdmin.Rbac;

/// <summary>
/// Plugin options. Bind from the <c>SuperAdmin</c> section of appsettings.json
/// or configure in code with <c>AddSuperAdmin(..., configure: o => ...)</c>.
/// </summary>
public sealed class SuperAdminOptions
{
    public const string SectionName = "SuperAdmin";

    internal const string DefaultLogo = "<b>Super</b> Admin";
    internal const string DefaultLogoMini = "<b>SA</b>";

    /// <summary>URL prefix of the admin panel. Default <c>admin</c> gives <c>/admin</c>.</summary>
    public string RoutePrefix { get; set; } = "admin";

    /// <summary>Name shown on the login page and in the browser title. The Panel settings page can replace it.</summary>
    public string Title { get; set; } = "Super Admin";

    /// <summary>Logo HTML in the header (trusted, from configuration).</summary>
    public string Logo { get; set; } = DefaultLogo;

    /// <summary>Logo HTML when the sidebar is collapsed (trusted, from configuration).</summary>
    public string LogoMini { get; set; } = DefaultLogoMini;

    /// <summary>Optional background image URL for the login page.</summary>
    public string? LoginBackgroundImage { get; set; }

    public ProtectionOptions Protection { get; set; } = new();
    public AuthOptions Auth { get; set; } = new();
    public DatabaseOptions Database { get; set; } = new();
    public CacheOptions Cache { get; set; } = new();
    public OperationLogOptions OperationLog { get; set; } = new();

    /// <summary>What admins change in the panel, with the values before and after, so that a change can be rolled back.</summary>
    public HistoryOptions History { get; set; } = new();

    /// <summary>The tree of the admin users and what flows up in it.</summary>
    public HierarchyOptions Hierarchy { get; set; } = new();
    public SeedOptions Seed { get; set; } = new();
    public UiOptions UI { get; set; } = new();

    /// <summary>Defaults of the user manual under each page.</summary>
    public ManualOptions Manual { get; set; } = new();

    /// <summary>
    /// The application's own page manuals. The key is the page's path in the panel, such as <c>posts</c> or
    /// <c>posts/{id}/edit</c>, with the wildcards of the permission rules; start it with <c>/</c> for a page outside the panel.
    /// A key of a built-in page (<c>auth/users</c>, <c>dashboard</c>) replaces the panel's manual of that page.
    /// </summary>
    public Dictionary<string, PageManual> Manuals { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Base path with a leading slash, for example <c>/admin</c>. Empty when the prefix is empty.</summary>
    public string BasePath => string.IsNullOrWhiteSpace(RoutePrefix) ? "" : "/" + RoutePrefix.Trim().Trim('/');
}

/// <summary>Which requests the URL guard protects.</summary>
public enum ProtectionScope
{
    /// <summary>Only paths listed in <see cref="ProtectionOptions.Paths"/> (default: the admin prefix).</summary>
    Prefix,

    /// <summary>Every request of the application, except anonymous paths and <c>[AllowAnonymous]</c> endpoints.</summary>
    All,
}

public sealed class ProtectionOptions
{
    public ProtectionScope Scope { get; set; } = ProtectionScope.Prefix;

    /// <summary>Path prefixes to protect when <see cref="Scope"/> is <see cref="ProtectionScope.Prefix"/>. Empty means the admin prefix.</summary>
    public List<string> Paths { get; set; } = new();

    /// <summary>Extra path patterns that never require login (same syntax as permission routes).</summary>
    public List<string> AnonymousPaths { get; set; } = new();

    /// <summary>Path patterns treated as API: they get 401/403 instead of redirects. Empty means <c>/{prefix}/api/*</c>.</summary>
    public List<string> ApiPaths { get; set; } = new();

    /// <summary>
    /// When true (default), static assets (<c>MapStaticAssets()</c> endpoints) and Blazor framework requests
    /// (<c>/_framework/*</c>, <c>/_blazor</c>, <c>/_blazor/*</c>) inside the protected scope need a signed-in admin user,
    /// but no URL permission. Without this, users without a matching URL rule get no CSS/JS and no Blazor circuit.
    /// Blazor pages stay protected by <c>[HasUrlPermission]</c>. To serve these paths without login, add them to <see cref="AnonymousPaths"/>.
    /// </summary>
    public bool SkipUrlRulesForAssets { get; set; } = true;
}

public sealed class AuthOptions
{
    public string CookieName { get; set; } = ".SuperAdmin.Auth";
    public int ExpireMinutes { get; set; } = 60;
    public bool SlidingExpiration { get; set; } = true;
    public bool AllowRememberMe { get; set; } = true;
    public int RememberMeDays { get; set; } = 14;

    /// <summary>Use <see cref="CookieSecurePolicy.Always"/> in production (HTTPS only).</summary>
    public CookieSecurePolicy CookieSecurePolicy { get; set; } = CookieSecurePolicy.SameAsRequest;

    /// <summary>Failed password attempts before the account is locked.</summary>
    public int MaxFailedAttempts { get; set; } = 5;

    public int LockoutMinutes { get; set; } = 15;

    /// <summary>Maximum login posts per client IP per window. 0 disables the limit.</summary>
    public int LoginPermitLimit { get; set; } = 10;

    public int LoginWindowSeconds { get; set; } = 60;
    public int PasswordMinLength { get; set; } = 8;
    public int PasswordMaxLength { get; set; } = 128;

    /// <summary>
    /// Makes the <c>SuperAdmin</c> cookie the default authentication scheme, so <c>[Authorize]</c>,
    /// <c>AuthorizeView</c> and <c>HttpContext.User</c> see the admin user without extra host code.
    /// Leave false when the host has its own default scheme.
    /// </summary>
    public bool SetDefaultScheme { get; set; }

    /// <summary>Blazor Server only: how often an open circuit re-checks that the user is still active and the security stamp still matches.</summary>
    public double RevalidationMinutes { get; set; } = 1;

    /// <summary>
    /// Two-factor sign-in with an authenticator app (TOTP codes) and single-use recovery codes.
    /// <see cref="TwoFactorMode.Off"/> (default) hides it. The secrets are encrypted with ASP.NET Core Data Protection:
    /// persist its keys in production, or users with two-factor sign-in can only use their recovery codes after a restart.
    /// The Panel settings page can replace this value: read <c>IPanelSettings</c> for the one that applies.
    /// </summary>
    public TwoFactorMode TwoFactor { get; set; } = TwoFactorMode.Off;

    /// <summary>Account name shown in the authenticator app. Empty means <see cref="SuperAdminOptions.Title"/>.</summary>
    public string? TwoFactorIssuer { get; set; }
}

/// <summary>Two-factor sign-in policy. See <see cref="AuthOptions.TwoFactor"/>.</summary>
public enum TwoFactorMode
{
    /// <summary>Not used: no setup page, and sign-in asks only for the password, also for users who set it up earlier.</summary>
    Off,

    /// <summary>Each user may turn it on under Settings. Users who did are asked for a code at sign-in.</summary>
    Optional,

    /// <summary>Every user needs it. Users without it are sent to the setup page right after their password.</summary>
    Required,
}

public sealed class DatabaseOptions
{
    /// <summary>Prefix for every plugin table. Default <c>sa_</c> gives <c>sa_users</c>, <c>sa_roles</c>, ...</summary>
    public string TablePrefix { get; set; } = "sa_";

    /// <summary>Optional database schema (for example <c>admin</c> on SQL Server).</summary>
    public string? Schema { get; set; }

    /// <summary>What <c>InitializeSuperAdminAsync()</c> does with the schema. See <see cref="DatabaseMode"/>.</summary>
    public DatabaseMode Mode { get; set; } = DatabaseMode.Auto;

    /// <summary>
    /// Obsolete switch kept for 0.1.x configuration files. <c>false</c> is the same as <c>Mode = None</c>.
    /// </summary>
    public bool AutoMigrate { get; set; } = true;

    /// <summary>The effective mode, taking the obsolete <see cref="AutoMigrate"/> switch into account.</summary>
    public DatabaseMode EffectiveMode => AutoMigrate ? Mode : DatabaseMode.None;
}

/// <summary>How the plugin tables are created at startup.</summary>
public enum DatabaseMode
{
    /// <summary>Apply EF Core migrations if the host has them, otherwise create missing tables (default).</summary>
    Auto,

    /// <summary>Create missing plugin tables and add missing columns. Never runs migrations.</summary>
    Create,

    /// <summary>Apply the host's EF Core migrations only.</summary>
    Migrate,

    /// <summary>
    /// Do not touch the schema. Use this when tables are created by SQL scripts
    /// (see <c>GenerateSuperAdminSqlScript()</c>). Startup still fails fast if a table is missing.
    /// </summary>
    None,
}

public sealed class CacheOptions
{
    /// <summary>
    /// How often (seconds) each instance re-reads the RBAC version from the database.
    /// Only matters when several app instances share one database. 0 = never (single instance).
    /// </summary>
    public int VersionCheckSeconds { get; set; } = 5;

    /// <summary>Sliding lifetime of a cached user access snapshot.</summary>
    public int UserSnapshotMinutes { get; set; } = 10;
}

public sealed class OperationLogOptions
{
    /// <summary>The Panel settings page can replace this and <see cref="Methods"/>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>HTTP methods to log. Empty means POST, PUT, PATCH, DELETE.</summary>
    public List<string> Methods { get; set; } = new();

    /// <summary>Path patterns that are never logged. The log screen itself is always excluded.</summary>
    public List<string> Except { get; set; } = new();

    /// <summary>
    /// Extra names of inputs and columns that hold a secret, for the operation log and the change history. Names such as password,
    /// secret, token, api_key, private_key, recovery_code and authorization are always redacted.
    /// </summary>
    public List<string> RedactKeys { get; set; } = new();

    public int MaxBodyBytes { get; set; } = 65536;

    /// <summary>
    /// Store entries in the <c>sa_operation_logs</c> table (shown on the Operation log page).
    /// Set false when your own <c>IOperationLogSink</c> should be the only destination.
    /// </summary>
    public bool WriteToDatabase { get; set; } = true;

    /// <summary>Delete log rows older than this many days. 0 keeps everything.</summary>
    public int RetentionDays { get; set; } = 90;
}

/// <summary>The change history.</summary>
public sealed class HistoryOptions
{
    /// <summary>False keeps no changes. The ones that are already there stay, and can still be rolled back.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Tables or entity classes whose changes are not kept, such as <c>visits</c> or <c>Visit</c>.</summary>
    public List<string> Except { get; set; } = new();
}

public sealed class SeedOptions
{
    public bool Enabled { get; set; } = true;
    public string AdminUserName { get; set; } = "admin";

    /// <summary>
    /// Password for the first admin user. Use user-secrets, an environment variable or a vault.
    /// When empty: in Development a random password is printed to the console (never to the log);
    /// in other environments no admin user is created. Use <c>dotnet run -- superadmin seed-admin</c> instead.
    /// </summary>
    public string? AdminPassword { get; set; }

    /// <summary>Force the seeded admin to change the password at first login.</summary>
    public bool ForcePasswordChange { get; set; } = true;
}

/// <summary>Groups of built-in admin panel pages.</summary>
[Flags]
public enum SuperAdminPages
{
    None = 0,

    /// <summary>Login, logout, access denied, profile and password change.</summary>
    Account = 1,

    /// <summary>Dashboard, users, roles, permissions, menu, routes, operation log and panel settings.</summary>
    Management = 2,

    All = Account | Management,
}

public sealed class UiOptions
{
    /// <summary>False turns off every built-in page. The guard, the cookie and the services keep working.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Which built-in pages are mapped when <see cref="Enabled"/> is true.</summary>
    public SuperAdminPages Pages { get; set; } = SuperAdminPages.All;

    /// <summary>The pages that are actually mapped.</summary>
    public SuperAdminPages EffectivePages => Enabled ? Pages : SuperAdminPages.None;

    /// <summary>
    /// Extra stylesheets loaded after the package CSS on every panel page: the built-in pages, the sign-in page
    /// and Blazor pages that use <c>&lt;SuperAdminHead /&gt;</c>. Use them to set brand colours
    /// (<c>--sa-accent</c>, <c>--sa-sidebar-bg</c>, ...). Entries are app-relative (<c>~/css/admin.css</c>),
    /// root-relative (<c>/css/admin.css</c>) or absolute URLs. Local entries are public (no login needed),
    /// so the sign-in page can load them when <c>Protection:Scope</c> is <c>All</c>.
    /// </summary>
    public List<string> Stylesheets { get; set; } = new();

    /// <summary>
    /// Extra scripts loaded at the end of every panel page, after the package's and the template's scripts: the built-in pages,
    /// the sign-in page and Blazor pages that use <c>&lt;SuperAdminScripts /&gt;</c>. The same forms as <see cref="Stylesheets"/>.
    /// Extensions of SuperAdmin.Panel add theirs here.
    /// </summary>
    public List<string> Scripts { get; set; } = new();

    /// <summary>Light (default), dark, or auto (follows the browser's <c>prefers-color-scheme</c>).</summary>
    public SuperAdminColorMode ColorMode { get; set; } = SuperAdminColorMode.Light;

    /// <summary>Shows the footer with the package version and a link to super-admin.org under every panel page.</summary>
    public bool ShowFooter { get; set; } = true;

    /// <summary>
    /// The look of the panel until an admin picks another one on the Templates page: <c>bootstrap-classic</c> (default),
    /// <c>tailwind-light</c>, or the name of one of <see cref="Templates"/>.
    /// </summary>
    public string Template { get; set; } = SuperAdminTemplates.BootstrapClassic;

    /// <summary>
    /// The application's own templates, beside the package's two. A template is stylesheets and scripts over the same pages,
    /// so it can be a single stylesheet. Mistakes stop the application at startup.
    /// </summary>
    public List<SuperAdminTemplate> Templates { get; set; } = new();
}

/// <summary>Colour mode of the admin panel (Bootstrap 5.3 <c>data-bs-theme</c>).</summary>
public enum SuperAdminColorMode
{
    Light,
    Dark,

    /// <summary>Follows the browser's <c>prefers-color-scheme</c> and switches when it changes.</summary>
    Auto,
}

/// <summary>Well-known paths of the admin panel, computed from <see cref="SuperAdminOptions.RoutePrefix"/>.</summary>
public sealed class SuperAdminPaths
{
    public SuperAdminPaths(SuperAdminOptions options) => Base = options.BasePath;

    public string Base { get; }
    public string Dashboard => Base.Length == 0 ? "/" : Base;
    public string Login => Base + "/auth/login";
    public string Logout => Base + "/auth/logout";
    public string Denied => Base + "/auth/denied";
    public string Profile => Base + "/auth/setting";
    public string ChangePassword => Base + "/auth/setting/password";

    /// <summary>Second sign-in step: the authenticator or recovery code.</summary>
    public string TwoFactor => Base + "/auth/two-factor";

    /// <summary>Where a signed-in user turns two-factor sign-in on or off.</summary>
    public string TwoFactorSetup => Base + "/auth/setting/two-factor";
    public string Api => Base + "/api";
    public string Logs => Base + "/auth/logs";

    /// <summary>The change history, for super administrators.</summary>
    public string History => Base + "/auth/history";

    /// <summary>The settings of the whole panel.</summary>
    public string PanelSettings => Base + "/auth/panel";
    public string Templates => Base + "/auth/templates";
}
