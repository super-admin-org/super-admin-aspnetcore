using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Caching;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.Authentication;

public enum LoginStatus
{
    Success,
    InvalidCredentials,
    LockedOut,
    TooManyRequests,
}

public sealed record LoginResult(LoginStatus Status, bool MustChangePassword = false)
{
    public bool Succeeded => Status == LoginStatus.Success;
}

/// <summary>Sign-in, sign-out and password change for admin users.</summary>
public sealed class LoginService
{
    private static readonly SaUser DummyUser = new();
    private static string? _dummyHash;

    private readonly SuperAdminDbContext _db;
    private readonly IPasswordHasher<SaUser> _hasher;
    private readonly IOptionsMonitor<SuperAdminOptions> _options;
    private readonly LoginRateLimiter _limiter;
    private readonly IRbacCache _cache;
    private readonly ILogger<LoginService> _log;

    public LoginService(
        SuperAdminDbContext db,
        IPasswordHasher<SaUser> hasher,
        IOptionsMonitor<SuperAdminOptions> options,
        LoginRateLimiter limiter,
        IRbacCache cache,
        ILogger<LoginService> log)
    {
        _db = db;
        _hasher = hasher;
        _options = options;
        _limiter = limiter;
        _cache = cache;
        _log = log;
    }

    public async Task<LoginResult> SignInAsync(HttpContext http, string userName, string password, bool rememberMe)
    {
        var auth = _options.CurrentValue.Auth;
        var ip = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        if (!_limiter.TryAcquire(ip))
        {
            _log.LogWarning("SuperAdmin: login rate limit hit for IP {Ip}.", ip);
            return new LoginResult(LoginStatus.TooManyRequests);
        }

        userName ??= "";
        password ??= "";
        var normalized = SaUser.Normalize(userName);
        var user = normalized.Length == 0 ? null : await _db.Users.FirstOrDefaultAsync(u => u.NormalizedUserName == normalized, http.RequestAborted);

        if (user is null)
        {
            // Same work as a real check, so response time does not reveal unknown user names.
            _dummyHash ??= _hasher.HashPassword(DummyUser, "dummy-password-for-timing");
            _hasher.VerifyHashedPassword(DummyUser, _dummyHash, password);
            return new LoginResult(LoginStatus.InvalidCredentials);
        }

        var now = DateTime.UtcNow;
        if (user.LockoutEnd is { } end && end > now)
        {
            return new LoginResult(LoginStatus.LockedOut);
        }

        var verification = _hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (verification == PasswordVerificationResult.Failed)
        {
            user.AccessFailedCount++;
            if (auth.MaxFailedAttempts > 0 && user.AccessFailedCount >= auth.MaxFailedAttempts)
            {
                user.LockoutEnd = now.AddMinutes(Math.Max(1, auth.LockoutMinutes));
                user.AccessFailedCount = 0;
                _log.LogWarning("SuperAdmin: user {UserName} locked out after failed logins.", user.UserName);
            }

            await _db.SaveChangesAsync(http.RequestAborted);
            return new LoginResult(user.LockoutEnd > now ? LoginStatus.LockedOut : LoginStatus.InvalidCredentials);
        }

        if (!user.IsActive)
        {
            return new LoginResult(LoginStatus.InvalidCredentials);
        }

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = _hasher.HashPassword(user, password);
        }

        user.AccessFailedCount = 0;
        user.LockoutEnd = null;
        user.LastLoginAt = now;
        user.LastLoginIp = ip;
        await _db.SaveChangesAsync(http.RequestAborted);

        await IssueCookieAsync(http, user, rememberMe && auth.AllowRememberMe);
        return new LoginResult(LoginStatus.Success, user.MustChangePassword);
    }

    public Task SignOutAsync(HttpContext http) => http.SignOutAsync(SuperAdminDefaults.Scheme);

    /// <summary>Changes the password of the signed-in user, ends their other sessions and keeps this one.</summary>
    public async Task ChangePasswordAsync(HttpContext http, int userId, string currentPassword, string newPassword, string confirmPassword)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, http.RequestAborted)
                   ?? throw new SuperAdminValidationException("User not found.");

        if (_hasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword ?? "") == PasswordVerificationResult.Failed)
        {
            throw new SuperAdminValidationException("The current password is not correct.");
        }

        if (newPassword != confirmPassword)
        {
            throw new SuperAdminValidationException("The new password and its confirmation do not match.");
        }

        if (string.Equals(currentPassword, newPassword, StringComparison.Ordinal))
        {
            throw new SuperAdminValidationException("The new password must be different from the current password.");
        }

        PasswordPolicy.Validate(newPassword, _options.CurrentValue.Auth);

        user.PasswordHash = _hasher.HashPassword(user, newPassword);
        user.MustChangePassword = false;
        user.SecurityStamp = Stamp.New();
        user.ConcurrencyStamp = Stamp.New();
        user.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(http.RequestAborted);
        await _cache.InvalidateAsync(http.RequestAborted);

        var current = await http.AuthenticateAsync(SuperAdminDefaults.Scheme);
        await IssueCookieAsync(http, user, current.Properties?.IsPersistent ?? false);
    }

    private async Task IssueCookieAsync(HttpContext http, SaUser user, bool persistent)
    {
        var claims = new List<Claim>
        {
            new(SuperAdminClaims.UserId, user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new(SuperAdminClaims.UserName, user.UserName),
            new(SuperAdminClaims.SecurityStamp, user.SecurityStamp),
        };
        var identity = new ClaimsIdentity(claims, SuperAdminDefaults.Scheme, SuperAdminClaims.UserName, ClaimTypes.Role);
        var properties = new AuthenticationProperties { IsPersistent = persistent, AllowRefresh = true };
        if (persistent)
        {
            properties.ExpiresUtc = DateTimeOffset.UtcNow.AddDays(Math.Max(1, _options.CurrentValue.Auth.RememberMeDays));
        }

        await http.SignInAsync(SuperAdminDefaults.Scheme, new ClaimsPrincipal(identity), properties);
    }
}

/// <summary>Fixed-window login limiter per client IP. In-process; independent of the host's rate limiter.</summary>
public sealed class LoginRateLimiter : IDisposable
{
    private readonly IOptionsMonitor<SuperAdminOptions> _options;
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly object _gate = new();

    public LoginRateLimiter(IOptionsMonitor<SuperAdminOptions> options) => _options = options;

    public bool TryAcquire(string key)
    {
        var o = _options.CurrentValue.Auth;
        if (o.LoginPermitLimit <= 0)
        {
            return true;
        }

        lock (_gate)
        {
            var counter = _cache.GetOrCreate(key, e =>
            {
                e.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(Math.Max(1, o.LoginWindowSeconds));
                return new Counter();
            })!;
            counter.Count++;
            return counter.Count <= o.LoginPermitLimit;
        }
    }

    public void Dispose() => _cache.Dispose();

    private sealed class Counter
    {
        public int Count;
    }
}

public static class PasswordPolicy
{
    public static void Validate(string? password, AuthOptions options)
    {
        if (string.IsNullOrEmpty(password) || password.Length < options.PasswordMinLength)
        {
            throw new SuperAdminValidationException($"The password must be at least {options.PasswordMinLength} characters.");
        }

        if (password.Length > options.PasswordMaxLength)
        {
            throw new SuperAdminValidationException($"The password must be at most {options.PasswordMaxLength} characters.");
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            throw new SuperAdminValidationException("The password cannot be only spaces.");
        }
    }
}
