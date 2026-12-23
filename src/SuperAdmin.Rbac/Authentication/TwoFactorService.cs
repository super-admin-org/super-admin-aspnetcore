using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Caching;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Events;
using SuperAdmin.Rbac.Management;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.Authentication;

/// <summary>A new authenticator secret, waiting to be confirmed with a first code.</summary>
/// <param name="Secret">Base32 secret for manual entry in the app.</param>
/// <param name="SetupToken">The secret, encrypted and valid for 15 minutes. Send it back with the first code.</param>
/// <param name="AuthenticatorUri">The <c>otpauth://</c> URI in the QR code.</param>
/// <param name="QrCodeSvg">The QR code as inline SVG markup.</param>
public sealed record TwoFactorSetup(string Secret, string SetupToken, string AuthenticatorUri, string QrCodeSvg);

/// <summary>Two-factor state of one user.</summary>
public sealed record TwoFactorStatus(bool Enabled, int RecoveryCodesLeft);

internal enum TwoFactorCheck
{
    Invalid,
    AuthenticatorCode,
    RecoveryCode,
}

/// <summary>
/// Two-factor sign-in with an authenticator app (TOTP) and single-use recovery codes. See <see cref="AuthOptions.TwoFactor"/>.
/// Secrets are encrypted with ASP.NET Core Data Protection; recovery codes are stored as SHA-256 hashes.
/// </summary>
public sealed class TwoFactorService
{
    public const int RecoveryCodeCount = 10;

    // 31 symbols without look-alikes (0/o, 1/l/i): 12 of them give about 59 bits per code.
    private const string RecoveryAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";
    private const int RecoveryCodeLength = 12;
    private static readonly TimeSpan SetupLifetime = TimeSpan.FromMinutes(15);

    private readonly IDbContextFactory<SuperAdminDbContext> _dbs;
    private readonly IDataProtector _secrets;
    private readonly IDataProtector _setup;
    private readonly IPasswordHasher<SaUser> _hasher;
    private readonly IOptionsMonitor<SuperAdminOptions> _options;
    private readonly IPanelSettings _settings;
    private readonly IRbacCache _cache;
    private readonly SuperAdminEventDispatcher _events;
    private readonly TimeProvider _time;
    private readonly ILogger<TwoFactorService> _log;

    public TwoFactorService(
        IDbContextFactory<SuperAdminDbContext> dbs,
        IDataProtectionProvider protection,
        IPasswordHasher<SaUser> hasher,
        IOptionsMonitor<SuperAdminOptions> options,
        IPanelSettings settings,
        IRbacCache cache,
        SuperAdminEventDispatcher events,
        TimeProvider time,
        ILogger<TwoFactorService> log)
    {
        _dbs = dbs;
        _secrets = protection.CreateProtector("SuperAdmin.Rbac.TwoFactor.Secret");
        _setup = protection.CreateProtector("SuperAdmin.Rbac.TwoFactor.Setup");
        _hasher = hasher;
        _options = options;
        _settings = settings;
        _cache = cache;
        _events = events;
        _time = time;
        _log = log;
    }

    /// <summary>The mode that applies: the choice of the Panel settings page, or <see cref="AuthOptions.TwoFactor"/>.</summary>
    public TwoFactorMode Mode => _settings.Current.TwoFactor;

    /// <summary>False when <see cref="Mode"/> is <see cref="TwoFactorMode.Off"/>.</summary>
    public bool IsAvailable => Mode != TwoFactorMode.Off;

    public async Task<TwoFactorStatus> GetStatusAsync(int userId, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct)
                   ?? throw new SuperAdminValidationException("User not found.");
        return new TwoFactorStatus(user.TwoFactorEnabled, RecoveryCodesLeft(user));
    }

    /// <summary>A new secret and its QR code. Nothing is saved until <see cref="EnableAsync"/>.</summary>
    public TwoFactorSetup BeginSetup(AccessSnapshot user)
    {
        var secret = Totp.GenerateSecret();
        return Setup(user, secret, SetupProtector(user.UserId).Protect(secret, SetupLifetime));
    }

    /// <summary>The setup of <paramref name="setupToken"/> again (after a wrong code), or null when it expired.</summary>
    public TwoFactorSetup? ResumeSetup(AccessSnapshot user, string? setupToken) =>
        UnprotectSetup(user.UserId, setupToken) is { } secret ? Setup(user, secret, setupToken!) : null;

    /// <summary>
    /// Turns two-factor sign-in on after the first code from the app matched. Signs out the user's other sessions
    /// and keeps this one. Returns the recovery codes: show them once, they are stored only as hashes.
    /// </summary>
    public async Task<IReadOnlyList<string>> EnableAsync(HttpContext http, int userId, string? setupToken, string? code)
    {
        RequireAvailable();
        var ct = http.RequestAborted;
        var secret = UnprotectSetup(userId, setupToken)
                     ?? throw new SuperAdminValidationException("The setup expired. Scan the new QR code and enter a new code.");
        var step = Totp.Verify(Base32.Decode(secret), code, _time.GetUtcNow())
                   ?? throw new SuperAdminValidationException("The code is not correct. Check that the time on your phone is right and try again.");

        await using var db = await _dbs.CreateDbContextAsync(ct);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct)
                   ?? throw new SuperAdminValidationException("User not found.");
        if (user.TwoFactorEnabled)
        {
            throw new SuperAdminValidationException("Two-factor sign-in is already on.");
        }

        var codes = NewRecoveryCodes();
        user.TwoFactorSecret = _secrets.Protect(secret);
        user.TwoFactorRecoveryCodes = string.Join(';', codes.Select(HashRecoveryCode));
        user.TwoFactorLastStep = step;
        await SaveAsync(db, user, newSession: true, ct);
        await LoginService.IssueSessionAsync(http, user, await IsPersistentAsync(http), twoFactor: true, _options.CurrentValue, _time);
        await RaiseAsync(user, UserChangeKind.TwoFactorEnabled, ct);
        return codes;
    }

    /// <summary>Turns two-factor sign-in off for the signed-in user. Needs the password. Signs out the other sessions.</summary>
    public async Task DisableAsync(HttpContext http, int userId, string? password)
    {
        var ct = http.RequestAborted;
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var user = await LoadWithPasswordAsync(db, userId, password, ct);
        Clear(user);
        await SaveAsync(db, user, newSession: true, ct);
        await LoginService.IssueSessionAsync(http, user, await IsPersistentAsync(http), twoFactor: false, _options.CurrentValue, _time);
        await RaiseAsync(user, UserChangeKind.TwoFactorDisabled, ct);
    }

    /// <summary>Replaces all recovery codes of the signed-in user. Needs the password.</summary>
    public async Task<IReadOnlyList<string>> RegenerateRecoveryCodesAsync(HttpContext http, int userId, string? password)
    {
        RequireAvailable();
        var ct = http.RequestAborted;
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var user = await LoadWithPasswordAsync(db, userId, password, ct);
        if (!user.TwoFactorEnabled)
        {
            throw new SuperAdminValidationException("Two-factor sign-in is off.");
        }

        var codes = NewRecoveryCodes();
        user.TwoFactorRecoveryCodes = string.Join(';', codes.Select(HashRecoveryCode));
        await SaveAsync(db, user, newSession: false, ct);
        await RaiseAsync(user, UserChangeKind.RecoveryCodesRegenerated, ct);
        return codes;
    }

    /// <summary>
    /// Checks a sign-in code: a 6-digit authenticator code, or a recovery code. On success it updates
    /// <paramref name="user"/> (last used step, or removes the recovery code); the caller saves it.
    /// </summary>
    internal TwoFactorCheck Verify(SaUser user, string? code, DateTimeOffset now)
    {
        if (user.TwoFactorSecret is null || string.IsNullOrWhiteSpace(code))
        {
            return TwoFactorCheck.Invalid;
        }

        var compact = string.Concat(code.Where(c => c != '-' && !char.IsWhiteSpace(c)));
        if (compact.Length == Totp.Digits && compact.All(char.IsAsciiDigit))
        {
            byte[] key;
            try
            {
                key = Base32.Decode(_secrets.Unprotect(user.TwoFactorSecret));
            }
            catch (CryptographicException)
            {
                // Recovery codes still work: they do not depend on the Data Protection keys.
                _log.LogError(
                    "SuperAdmin: the authenticator secret of user {UserName} cannot be decrypted. The Data Protection keys changed " +
                    "(persist them in production). The user can sign in with a recovery code, or an administrator can reset two-factor sign-in.",
                    user.UserName);
                return TwoFactorCheck.Invalid;
            }

            if (Totp.Verify(key, compact, now, user.TwoFactorLastStep) is not { } step)
            {
                return TwoFactorCheck.Invalid;
            }

            user.TwoFactorLastStep = step;
            return TwoFactorCheck.AuthenticatorCode;
        }

        var hashes = (user.TwoFactorRecoveryCodes ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        var given = Encoding.ASCII.GetBytes(HashRecoveryCode(compact));
        var index = hashes.FindIndex(h => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(h), given));
        if (index < 0)
        {
            return TwoFactorCheck.Invalid;
        }

        hashes.RemoveAt(index);
        user.TwoFactorRecoveryCodes = hashes.Count == 0 ? null : string.Join(';', hashes);
        return TwoFactorCheck.RecoveryCode;
    }

    public static int RecoveryCodesLeft(SaUser user) =>
        user.TwoFactorRecoveryCodes?.Split(';', StringSplitOptions.RemoveEmptyEntries).Length ?? 0;

    /// <summary>Removes the authenticator and the recovery codes. The caller saves and changes the security stamp.</summary>
    internal static void Clear(SaUser user)
    {
        user.TwoFactorSecret = null;
        user.TwoFactorRecoveryCodes = null;
        user.TwoFactorLastStep = null;
    }

    private TwoFactorSetup Setup(AccessSnapshot user, string secret, string token)
    {
        var o = _options.CurrentValue;
        var issuer = string.IsNullOrWhiteSpace(o.Auth.TwoFactorIssuer) ? _settings.Current.Title : o.Auth.TwoFactorIssuer.Trim();
        var uri = Totp.AuthenticatorUri(issuer, user.UserName, secret);
        return new TwoFactorSetup(secret, token, uri, QrCode.Encode(uri).ToSvg());
    }

    private ITimeLimitedDataProtector SetupProtector(int userId) =>
        _setup.CreateProtector(userId.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToTimeLimitedDataProtector();

    private string? UnprotectSetup(int userId, string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        try
        {
            return SetupProtector(userId).Unprotect(token);
        }
        catch (CryptographicException)
        {
            return null; // expired, tampered with, or made for another user
        }
    }

    private void RequireAvailable()
    {
        if (!IsAvailable)
        {
            throw new SuperAdminValidationException("Two-factor sign-in is turned off.");
        }
    }

    private async Task<SaUser> LoadWithPasswordAsync(SuperAdminDbContext db, int userId, string? password, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct)
                   ?? throw new SuperAdminValidationException("User not found.");
        if (_hasher.VerifyHashedPassword(user, user.PasswordHash, password ?? "") == PasswordVerificationResult.Failed)
        {
            throw new SuperAdminValidationException("The password is not correct.");
        }

        return user;
    }

    private async Task SaveAsync(SuperAdminDbContext db, SaUser user, bool newSession, CancellationToken ct)
    {
        if (newSession)
        {
            user.SecurityStamp = Stamp.New();
        }

        user.ConcurrencyStamp = Stamp.New();
        user.UpdatedAt = _time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await _cache.InvalidateAsync(ct);
    }

    private static async Task<bool> IsPersistentAsync(HttpContext http) =>
        (await http.AuthenticateAsync(SuperAdminDefaults.Scheme)).Properties?.IsPersistent ?? false;

    private Task RaiseAsync(SaUser user, UserChangeKind kind, CancellationToken ct) =>
        _events.UserChangedAsync(new UserChangedEvent(kind, user.Id, user.UserName, new EventActor(user.Id, user.UserName), _time.GetUtcNow()), ct);

    private static string[] NewRecoveryCodes() =>
        Enumerable.Range(0, RecoveryCodeCount)
            .Select(_ => RandomNumberGenerator.GetString(RecoveryAlphabet, RecoveryCodeLength))
            .Select(c => $"{c[..4]}-{c[4..8]}-{c[8..]}")
            .ToArray();

    // Codes have about 59 bits of entropy, so a fast hash is enough; the input ignores case, spaces and hyphens.
    private static string HashRecoveryCode(string code)
    {
        var compact = string.Concat(code.Where(c => c != '-' && !char.IsWhiteSpace(c))).ToLowerInvariant();
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(compact)));
    }
}
