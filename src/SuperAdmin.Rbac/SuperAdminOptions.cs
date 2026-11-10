using Microsoft.AspNetCore.Http;

namespace SuperAdmin.Rbac;

/// <summary>
/// Plugin options. Bind from the <c>SuperAdmin</c> section of appsettings.json
/// or configure in code with <c>AddSuperAdmin(..., configure: o => ...)</c>.
/// </summary>
public sealed class SuperAdminOptions
{
    public const string SectionName = "SuperAdmin";

    /// <summary>URL prefix of the admin panel. Default <c>admin</c> gives <c>/admin</c>.</summary>
    public string RoutePrefix { get; set; } = "admin";

    /// <summary>Name shown on the login page and in the browser title.</summary>
    public string Title { get; set; } = "Super Admin";

    /// <summary>Logo HTML in the header (trusted, from configuration).</summary>
    public string Logo { get; set; } = "<b>Super</b> Admin";

    /// <summary>Logo HTML when the sidebar is collapsed (trusted, from configuration).</summary>
    public string LogoMini { get; set; } = "<b>SA</b>";

    /// <summary>Optional background image URL for the login page.</summary>
    public string? LoginBackgroundImage { get; set; }

    public ProtectionOptions Protection { get; set; } = new();
    public AuthOptions Auth { get; set; } = new();
    public DatabaseOptions Database { get; set; } = new();
    public CacheOptions Cache { get; set; } = new();
    public OperationLogOptions OperationLog { get; set; } = new();
    public SeedOptions Seed { get; set; } = new();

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
}

public sealed class DatabaseOptions
{
    /// <summary>Prefix for every plugin table. Default <c>sa_</c> gives <c>sa_users</c>, <c>sa_roles</c>, ...</summary>
    public string TablePrefix { get; set; } = "sa_";

    /// <summary>Optional database schema (for example <c>admin</c> on SQL Server).</summary>
    public string? Schema { get; set; }

    /// <summary>
    /// On <c>InitializeSuperAdminAsync()</c>: apply migrations if the host added them,
    /// otherwise create the plugin tables if they are missing.
    /// </summary>
    public bool AutoMigrate { get; set; } = true;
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
    public bool Enabled { get; set; } = true;

    /// <summary>HTTP methods to log. Empty means POST, PUT, PATCH, DELETE.</summary>
    public List<string> Methods { get; set; } = new();

    /// <summary>Path patterns that are never logged. The log screen itself is always excluded.</summary>
    public List<string> Except { get; set; } = new();

    /// <summary>Extra input keys to redact. Keys containing password, secret, token, apikey or authorization are always redacted.</summary>
    public List<string> RedactKeys { get; set; } = new();

    public int MaxBodyBytes { get; set; } = 65536;

    /// <summary>Delete log rows older than this many days. 0 keeps everything.</summary>
    public int RetentionDays { get; set; } = 90;
}

public sealed class SeedOptions
{
    public bool Enabled { get; set; } = true;
    public string AdminUserName { get; set; } = "admin";

    /// <summary>Password for the first admin user. When empty, a random password is generated and written once to the log.</summary>
    public string? AdminPassword { get; set; }

    /// <summary>Force the seeded admin to change the password at first login.</summary>
    public bool ForcePasswordChange { get; set; } = true;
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
    public string Api => Base + "/api";
    public string Logs => Base + "/auth/logs";
}
