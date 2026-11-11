using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Caching;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Events;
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

    private readonly IDbContextFactory<SuperAdminDbContext> _dbs;
    private readonly IPasswordHasher<SaUser> _hasher;
    private readonly IOptionsMonitor<SuperAdminOptions> _options;
    private readonly LoginRateLimiter _limiter;
    private readonly IRbacCache _cache;
    private readonly SuperAdminEventDispatcher _events;
    private readonly TimeProvider _time;
    private readonly ILogger<LoginService> _log;

    public LoginService(
        IDbContextFactory<SuperAdminDbContext> dbs,
        IPasswordHasher<SaUser> hasher,
        IOptionsMonitor<SuperAdminOptions> options,
        LoginRateLimiter limiter,
        IRbacCache cache,
        SuperAdminEventDispatcher events,
        TimeProvider time,
        ILogger<LoginService> log)
    {
        _dbs = dbs;
        _hasher = hasher;
        _options = options;
        _limiter = limiter;
        _cache = cache;
        _events = events;
        _time = time;
        _log = log;
    }

    public async Task<LoginResult> SignInAsync(HttpContext http, string userName, string password, bool rememberMe)
    {
        var auth = _options.CurrentValue.Auth;
        var ip = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var ct = http.RequestAborted;
        userName ??= "";
        password ??= "";

        if (!_limiter.TryAcquire(ip))
        {
            _log.LogWarning("SuperAdmin: login rate limit hit for IP {Ip}.", ip);
            await FailedAsync(userName, null, SignInFailureReason.RateLimited, ip, ct);
            return new LoginResult(LoginStatus.TooManyRequests);
        }

        await using var db = await _dbs.CreateDbContextAsync(ct);
        var normalized = SaUser.Normalize(userName);
        var user = normalized.Length == 0 ? null : await db.Users.FirstOrDefaultAsync(u => u.NormalizedUserName == normalized, ct);

        if (user is null)
        {
            // Same work as a real check, so response time does not reveal unknown user names.
            _dummyHash ??= _hasher.HashPassword(DummyUser, "dummy-password-for-timing");
            _hasher.VerifyHashedPassword(DummyUser, _dummyHash, password);
            await FailedAsync(userName, null, SignInFailureReason.UnknownUser, ip, ct);
            return new LoginResult(LoginStatus.InvalidCredentials);
        }

        var now = _time.GetUtcNow().UtcDateTime;
        if (user.LockoutEnd is { } end && end > now)
        {
            await FailedAsync(user.UserName, user.Id, SignInFailureReason.LockedOut, ip, ct);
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

            await db.SaveChangesAsync(ct);
            var locked = user.LockoutEnd > now;
            await FailedAsync(user.UserName, user.Id, locked ? SignInFailureReason.LockedOut : SignInFailureReason.WrongPassword, ip, ct);
            return new LoginResult(locked ? LoginStatus.LockedOut : LoginStatus.InvalidCredentials);
        }

        if (!user.IsActive)
        {
            await FailedAsync(user.UserName, user.Id, SignInFailureReason.Inactive, ip, ct);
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
        await db.SaveChangesAsync(ct);

        var persistent = rememberMe && auth.AllowRememberMe;
        await IssueCookieAsync(http, user, persistent);
        await _events.SignedInAsync(new SignedInEvent(user.Id, user.UserName, ip, persistent, _time.GetUtcNow()), ct);
        return new LoginResult(LoginStatus.Success, user.MustChangePassword);
    }

    public async Task SignOutAsync(HttpContext http)
    {
        var result = await http.AuthenticateAsync(SuperAdminDefaults.Scheme);
        await http.SignOutAsync(SuperAdminDefaults.Scheme);

        var principal = result.Succeeded ? result.Principal : null;
        int? userId = int.TryParse(principal?.FindFirst(SuperAdminClaims.UserId)?.Value, out var id) ? id : null;
        await _events.SignedOutAsync(
            new SignedOutEvent(userId, principal?.FindFirst(SuperAdminClaims.UserName)?.Value, http.Connection.RemoteIpAddress?.ToString(), _time.GetUtcNow()),
            http.RequestAborted);
    }

    /// <summary>Changes the password of the signed-in user, ends their other sessions and keeps this one.</summary>
    public async Task ChangePasswordAsync(HttpContext http, int userId, string currentPassword, string newPassword, string confirmPassword)
    {
        var ct = http.RequestAborted;
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct)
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
        user.UpdatedAt = _time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);

        var current = await http.AuthenticateAsync(SuperAdminDefaults.Scheme);
        await IssueCookieAsync(http, user, current.Properties?.IsPersistent ?? false);
        await _events.UserChangedAsync(
            new UserChangedEvent(UserChangeKind.PasswordChanged, user.Id, user.UserName, new EventActor(user.Id, user.UserName), _time.GetUtcNow()), ct);
    }

    private Task FailedAsync(string userName, int? userId, SignInFailureReason reason, string ip, CancellationToken ct) =>
        _events.SignInFailedAsync(new SignInFailedEvent(userName, userId, reason, ip, _time.GetUtcNow()), ct);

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
            properties.ExpiresUtc = _time.GetUtcNow().AddDays(Math.Max(1, _options.CurrentValue.Auth.RememberMeDays));
        }

        await http.SignInAsync(SuperAdminDefaults.Scheme, new ClaimsPrincipal(identity), properties);
    }
}

/// <summary>Fixed-window login limiter per client IP. In-process; independent of the host's rate limiter.</summary>
public sealed class LoginRateLimiter
{
    private readonly IOptionsMonitor<SuperAdminOptions> _options;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, Window> _windows = new(StringComparer.Ordinal);
    private DateTimeOffset _nextSweep;

    public LoginRateLimiter(IOptionsMonitor<SuperAdminOptions> options, TimeProvider time)
    {
        _options = options;
        _time = time;
        _nextSweep = time.GetUtcNow();
    }

    public bool TryAcquire(string key)
    {
        var o = _options.CurrentValue.Auth;
        if (o.LoginPermitLimit <= 0)
        {
            return true;
        }

        var now = _time.GetUtcNow();
        var length = TimeSpan.FromSeconds(Math.Max(1, o.LoginWindowSeconds));
        Sweep(now);

        var window = _windows.AddOrUpdate(
            key,
            _ => new Window(now, 1),
            (_, w) => now - w.Start >= length ? new Window(now, 1) : w with { Count = w.Count + 1 });
        return window.Count <= o.LoginPermitLimit;
    }

    /// <summary>Drops expired windows once a minute, so the dictionary does not grow without bound.</summary>
    private void Sweep(DateTimeOffset now)
    {
        if (now < _nextSweep)
        {
            return;
        }

        _nextSweep = now.AddMinutes(1);
        var maxAge = TimeSpan.FromSeconds(Math.Max(1, _options.CurrentValue.Auth.LoginWindowSeconds));
        foreach (var (key, window) in _windows)
        {
            if (now - window.Start >= maxAge)
            {
                _windows.TryRemove(KeyValuePair.Create(key, window));
            }
        }
    }

    private sealed record Window(DateTimeOffset Start, int Count);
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
