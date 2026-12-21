using System.Text.Json;

namespace SuperAdmin.Rbac.Domain;

/// <summary>Admin panel user. All timestamps are UTC.</summary>
public class SaUser
{
    public int Id { get; set; }
    public string UserName { get; set; } = "";
    public string NormalizedUserName { get; set; } = "";
    public string? Email { get; set; }
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string? AvatarUrl { get; set; }
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
    public string SecurityStamp { get; set; } = Stamp.New();
    public int AccessFailedCount { get; set; }
    public DateTime? LockoutEnd { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public string? LastLoginIp { get; set; }
    public string ConcurrencyStamp { get; set; } = Stamp.New();
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Host-defined extra fields (mobile, employee id, ...) as a JSON object of strings.
    /// Use <see cref="GetAttributes"/> and <see cref="SetAttributes"/> instead of writing JSON by hand.
    /// </summary>
    public string? Attributes { get; set; }

    /// <summary>Authenticator secret, encrypted with ASP.NET Core Data Protection. Null when two-factor sign-in is off.</summary>
    public string? TwoFactorSecret { get; set; }

    /// <summary>SHA-256 hashes of the unused recovery codes, separated by <c>;</c>.</summary>
    public string? TwoFactorRecoveryCodes { get; set; }

    /// <summary>Time step of the last accepted authenticator code, so a code cannot be used twice.</summary>
    public long? TwoFactorLastStep { get; set; }

    /// <summary>True when the user has set up an authenticator app.</summary>
    public bool TwoFactorEnabled => TwoFactorSecret is not null;

    public List<SaUserRole> Roles { get; set; } = new();
    public List<SaUserPermission> Permissions { get; set; } = new();

    /// <summary>Normalizes a user name for unique lookup.</summary>
    public static string Normalize(string userName) => userName.Trim().ToUpperInvariant();

    /// <summary>The extra fields stored in <see cref="Attributes"/>. Empty when none are set.</summary>
    public IReadOnlyDictionary<string, string> GetAttributes() => UserAttributes.Parse(Attributes);

    /// <summary>Replaces the extra fields. Null or empty values are removed.</summary>
    public void SetAttributes(IEnumerable<KeyValuePair<string, string?>>? values) => Attributes = UserAttributes.Serialize(values);
}

/// <summary>JSON helpers for <see cref="SaUser.Attributes"/>.</summary>
public static class UserAttributes
{
    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();

    public static IReadOnlyDictionary<string, string> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Empty;
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) is { } values
                ? new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase)
                : Empty;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    public static string? Serialize(IEnumerable<KeyValuePair<string, string?>>? values)
    {
        var clean = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in values ?? Enumerable.Empty<KeyValuePair<string, string?>>())
        {
            var k = key?.Trim();
            if (!string.IsNullOrEmpty(k) && !string.IsNullOrEmpty(value))
            {
                clean[k] = value;
            }
        }

        return clean.Count == 0 ? null : JsonSerializer.Serialize(clean);
    }
}

public class SaRole
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string? Description { get; set; }

    /// <summary>Members bypass every permission and URL check.</summary>
    public bool IsSuperAdmin { get; set; }

    /// <summary>System roles cannot be deleted and their slug cannot change.</summary>
    public bool IsSystem { get; set; }

    public string ConcurrencyStamp { get; set; } = Stamp.New();
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public List<SaUserRole> Users { get; set; } = new();
    public List<SaRolePermission> Permissions { get; set; } = new();
    public List<SaRoleMenu> Menus { get; set; } = new();
}

public class SaPermission
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string? GroupName { get; set; }
    public string? Description { get; set; }
    public bool IsSystem { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public List<SaPermissionRoute> Routes { get; set; } = new();
    public List<SaRolePermission> Roles { get; set; } = new();
    public List<SaUserPermission> Users { get; set; } = new();
}

/// <summary>One URL rule of a permission: HTTP methods (empty = any) + path pattern.</summary>
public class SaPermissionRoute
{
    private string _httpMethods = "";

    public int Id { get; set; }
    public int PermissionId { get; set; }

    /// <summary>Comma-separated HTTP methods; empty means any method. Oracle stores '' as NULL, which reads back as "".</summary>
    public string HttpMethods { get => _httpMethods; set => _httpMethods = value ?? ""; }

    public string PathPattern { get; set; } = "";
    public int SortOrder { get; set; }

    public SaPermission? Permission { get; set; }
}

public class SaMenu
{
    public int Id { get; set; }
    public int? ParentId { get; set; }
    public int SortOrder { get; set; }
    public string Title { get; set; } = "";
    public string Icon { get; set; } = "icon-bars";

    /// <summary>App-relative path (<c>/admin/posts</c>), absolute http(s) URL, or null for a group header.</summary>
    public string? Url { get; set; }

    public string Target { get; set; } = "_self";
    public int? PermissionId { get; set; }

    /// <summary>When true, the item is visible only if the user may GET its URL.</summary>
    public bool CheckUrlAccess { get; set; } = true;

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public SaMenu? Parent { get; set; }
    public List<SaMenu> Children { get; set; } = new();
    public SaPermission? Permission { get; set; }
    public List<SaRoleMenu> Roles { get; set; } = new();
}

public class SaUserRole
{
    public int UserId { get; set; }
    public int RoleId { get; set; }
    public SaUser? User { get; set; }
    public SaRole? Role { get; set; }
}

public class SaRolePermission
{
    public int RoleId { get; set; }
    public int PermissionId { get; set; }
    public SaRole? Role { get; set; }
    public SaPermission? Permission { get; set; }
}

public class SaUserPermission
{
    public int UserId { get; set; }
    public int PermissionId { get; set; }
    public SaUser? User { get; set; }
    public SaPermission? Permission { get; set; }
}

public class SaRoleMenu
{
    public int RoleId { get; set; }
    public int MenuId { get; set; }
    public SaRole? Role { get; set; }
    public SaMenu? Menu { get; set; }
}

public class SaOperationLog
{
    public long Id { get; set; }
    public int? UserId { get; set; }
    public string? UserName { get; set; }
    public string Method { get; set; } = "";
    public string Path { get; set; } = "";
    public string? QueryString { get; set; }
    public string? Ip { get; set; }
    public string? UserAgent { get; set; }
    public string? Input { get; set; }
    public int StatusCode { get; set; }
    public int DurationMs { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class SaSetting
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

internal static class Stamp
{
    public static string New() => Guid.NewGuid().ToString("N");
}
