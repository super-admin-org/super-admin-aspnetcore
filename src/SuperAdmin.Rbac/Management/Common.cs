using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Data;

namespace SuperAdmin.Rbac.Management;

/// <summary>Business rule violation. The message is safe to show to the user.</summary>
public sealed class SuperAdminValidationException : Exception
{
    public SuperAdminValidationException(string message) : base(message)
    {
    }
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize)
{
    public int TotalPages => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));
}

internal static partial class Rules
{
    [GeneratedRegex(@"^\*$|^[a-z0-9]+([._-][a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SlugRegex();

    public static string RequireText(string? value, string field, int maxLength)
    {
        var v = value?.Trim() ?? "";
        if (v.Length == 0)
        {
            throw new SuperAdminValidationException($"{field} is required.");
        }

        if (v.Length > maxLength)
        {
            throw new SuperAdminValidationException($"{field} must be at most {maxLength} characters.");
        }

        return v;
    }

    public static string? OptionalText(string? value, string field, int maxLength)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v))
        {
            return null;
        }

        if (v.Length > maxLength)
        {
            throw new SuperAdminValidationException($"{field} must be at most {maxLength} characters.");
        }

        return v;
    }

    public static string Slug(string? value, int maxLength)
    {
        var slug = RequireText(value, "Slug", maxLength).ToLowerInvariant();
        if (!SlugRegex().IsMatch(slug))
        {
            throw new SuperAdminValidationException("Slug may contain only lowercase letters, digits, '.', '-' and '_' (for example 'posts.edit').");
        }

        return slug;
    }

    /// <summary>Only app-relative paths and http(s) URLs. Blocks <c>javascript:</c> and similar schemes.</summary>
    public static string? MenuUrl(string? value)
    {
        var url = value?.Trim();
        if (string.IsNullOrEmpty(url))
        {
            return null;
        }

        if (url.Length > 500)
        {
            throw new SuperAdminValidationException("URL must be at most 500 characters.");
        }

        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return Uri.TryCreate(url, UriKind.Absolute, out _)
                ? url
                : throw new SuperAdminValidationException("URL is not a valid absolute URL.");
        }

        if (url.StartsWith("//", StringComparison.Ordinal) || url.Contains(':', StringComparison.Ordinal) || url.Contains('\\', StringComparison.Ordinal))
        {
            throw new SuperAdminValidationException("URL must be an app path such as '/admin/posts' or an http(s) URL.");
        }

        return PathNormalizer.Normalize(url);
    }

    public static async Task<HashSet<int>> SuperAdminRoleIdsAsync(SuperAdminDbContext db, CancellationToken ct) =>
        (await db.Roles.Where(r => r.IsSuperAdmin).Select(r => r.Id).ToListAsync(ct)).ToHashSet();

    /// <summary>Active users who are super admin through any role, optionally ignoring one user and/or one role.</summary>
    public static Task<int> CountActiveSuperAdminsAsync(SuperAdminDbContext db, int? exceptUserId, int? exceptRoleId, CancellationToken ct) =>
        db.Users.CountAsync(
            u => u.IsActive
                 && (exceptUserId == null || u.Id != exceptUserId)
                 && u.Roles.Any(ur => ur.Role!.IsSuperAdmin && (exceptRoleId == null || ur.RoleId != exceptRoleId)),
            ct);

    /// <summary>Blocks privilege escalation: non-super-admins may grant only what they hold themselves.</summary>
    public static async Task EnsureCanGrantAsync(
        SuperAdminDbContext db, AccessSnapshot actor, IEnumerable<int> addedRoleIds, IEnumerable<int> addedPermissionIds, CancellationToken ct)
    {
        if (actor.IsSuperAdmin)
        {
            return;
        }

        var roleIds = addedRoleIds.Distinct().ToList();
        if (roleIds.Count > 0)
        {
            var roles = await db.Roles.AsNoTracking()
                .Where(r => roleIds.Contains(r.Id))
                .Select(r => new { r.Name, r.IsSuperAdmin, Permissions = r.Permissions.Select(p => p.PermissionId).ToList() })
                .ToListAsync(ct);

            foreach (var role in roles)
            {
                if (role.IsSuperAdmin)
                {
                    throw new SuperAdminValidationException($"Only super administrators can assign the role '{role.Name}'.");
                }

                if (!actor.HasWildcard && role.Permissions.Any(p => !actor.PermissionIds.Contains(p)))
                {
                    throw new SuperAdminValidationException($"You cannot assign the role '{role.Name}' because it grants permissions you do not have.");
                }
            }
        }

        if (!actor.HasWildcard && addedPermissionIds.Any(p => !actor.PermissionIds.Contains(p)))
        {
            throw new SuperAdminValidationException("You cannot grant permissions that you do not have yourself.");
        }
    }
}
