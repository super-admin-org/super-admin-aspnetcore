using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using SuperAdmin.Rbac.Authentication;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Caching;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Management;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;

namespace SuperAdmin.Rbac.Tests;

public sealed class TotpTests
{
    private static readonly byte[] RfcKey = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory] // RFC 6238 appendix B, SHA-1
    [InlineData(59L, "94287082")]
    [InlineData(1111111109L, "07081804")]
    [InlineData(1111111111L, "14050471")]
    [InlineData(1234567890L, "89005924")]
    [InlineData(2000000000L, "69279037")]
    [InlineData(20000000000L, "65353130")]
    public void Matches_the_rfc_6238_test_vectors(long unixTime, string expected)
    {
        var step = Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(unixTime));
        Assert.Equal(expected, Totp.Compute(RfcKey, step, digits: 8));
        Assert.Equal(expected[2..], Totp.Compute(RfcKey, step));
    }

    [Fact]
    public void Accepts_one_step_of_drift_and_never_the_same_step_twice()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1234567890);
        var step = Totp.StepAt(now);

        Assert.Equal(step, Totp.Verify(RfcKey, Totp.Compute(RfcKey, step), now));
        Assert.Equal(step - 1, Totp.Verify(RfcKey, Totp.Compute(RfcKey, step - 1), now));
        Assert.Equal(step + 1, Totp.Verify(RfcKey, " " + Totp.Compute(RfcKey, step + 1)[..3] + " " + Totp.Compute(RfcKey, step + 1)[3..], now));
        Assert.Null(Totp.Verify(RfcKey, Totp.Compute(RfcKey, step - 2), now));
        Assert.Null(Totp.Verify(RfcKey, Totp.Compute(RfcKey, step + 2), now));

        // Replay: the step that was already used, and older ones, do not match again.
        Assert.Null(Totp.Verify(RfcKey, Totp.Compute(RfcKey, step), now, lastUsedStep: step));
        Assert.Null(Totp.Verify(RfcKey, Totp.Compute(RfcKey, step - 1), now, lastUsedStep: step));
        Assert.Equal(step + 1, Totp.Verify(RfcKey, Totp.Compute(RfcKey, step + 1), now, lastUsedStep: step));

        Assert.Null(Totp.Verify(RfcKey, "12345", now));
        Assert.Null(Totp.Verify(RfcKey, "abcdef", now));
        Assert.Null(Totp.Verify(RfcKey, null, now));
    }

    [Theory] // RFC 4648 section 10
    [InlineData("", "")]
    [InlineData("f", "MY")]
    [InlineData("fo", "MZXQ")]
    [InlineData("foo", "MZXW6")]
    [InlineData("foob", "MZXW6YQ")]
    [InlineData("fooba", "MZXW6YTB")]
    [InlineData("foobar", "MZXW6YTBOI")]
    public void Base32_matches_rfc_4648(string text, string base32)
    {
        Assert.Equal(base32, Base32.Encode(Encoding.ASCII.GetBytes(text)));
        Assert.Equal(text, Encoding.ASCII.GetString(Base32.Decode(base32.ToLowerInvariant() + "==")));
    }

    [Fact]
    public void Secrets_are_160_bit_and_the_uri_is_escaped()
    {
        var secret = Totp.GenerateSecret();
        Assert.Equal(32, secret.Length);
        Assert.Equal(20, Base32.Decode(secret).Length);

        Assert.Equal(
            "otpauth://totp/My%20App:jo%40example.com?secret=ABC&issuer=My%20App&digits=6&period=30",
            Totp.AuthenticatorUri("My App", "jo@example.com", "ABC"));
    }
}

public sealed class QrCodeTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(20, 2)]
    [InlineData(80, 5)]
    [InlineData(120, 7)] // first version with version information
    [InlineData(200, 10)] // first version with a 16-bit length
    [InlineData(500, 17)]
    [InlineData(990, 25)]
    [InlineData(1350, 30)]
    [InlineData(2331, 40)]
    public void Phone_readers_decode_every_size(int length, int expectedVersion)
    {
        var text = string.Concat(Enumerable.Range(0, length).Select(i => (char)('a' + i % 26)));
        var qr = QrCode.Encode(text);
        Assert.Equal(expectedVersion, qr.Version);
        Assert.Equal(text, Decode(qr));
    }

    [Fact]
    public void Decodes_an_authenticator_uri_with_non_ascii_text()
    {
        var uri = Totp.AuthenticatorUri("Café Admin", "zoë@example.com", Totp.GenerateSecret());
        Assert.Equal(uri, Decode(QrCode.Encode(uri)));
    }

    [Fact]
    public void Too_long_text_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => QrCode.Encode(new string('a', 2332)));
    }

    [Fact]
    public void Svg_has_a_white_background_and_one_path()
    {
        var svg = QrCode.Encode("hello").ToSvg();
        Assert.StartsWith("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 29 29\"", svg);
        Assert.Contains("fill=\"#fff\"", svg);
        Assert.Single(Regex.Matches(svg, "<path"));
    }

    private static string? Decode(QrCode qr)
    {
        const int scale = 4, border = 4;
        var size = (qr.Size + border * 2) * scale;
        var pixels = new byte[size * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                int mx = x / scale - border, my = y / scale - border;
                var dark = mx >= 0 && my >= 0 && mx < qr.Size && my < qr.Size && qr[mx, my];
                pixels[y * size + x] = dark ? (byte)0 : (byte)255;
            }
        }

        var bitmap = new BinaryBitmap(new HybridBinarizer(new RGBLuminanceSource(pixels, size, size, RGBLuminanceSource.BitmapFormat.Gray8)));
        var hints = new Dictionary<DecodeHintType, object> { [DecodeHintType.PURE_BARCODE] = true, [DecodeHintType.CHARACTER_SET] = "UTF-8" };
        return new QRCodeReader().decode(bitmap, hints)?.Text;
    }
}

public sealed class TwoFactorTests
{
    private const string Password = "Twofa#12345";

    [Fact]
    public async Task Optional_mode_signs_in_with_the_code_and_rejects_replays()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = App("Optional", clock);
        await CreateUserAsync(app, "twofa");

        var first = await app.LoginAsync("twofa", Password);
        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/admin/auth/setting")).StatusCode);
        var (secret, codes) = await EnrollAsync(first, clock);
        Assert.Equal(TwoFactorService.RecoveryCodeCount, codes.Count);
        Assert.All(codes, c => Assert.Matches("^[a-z2-9]{4}-[a-z2-9]{4}-[a-z2-9]{4}$", c));

        // The browser that turned it on stays signed in.
        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/admin/auth/setting")).StatusCode);

        // The password alone gives only the code page; the guard does not accept it as a sign-in.
        var second = app.Browser();
        var login = await SampleAppFactory.PostLoginAsync(second, "twofa", Password);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Equal("/admin/auth/two-factor", login.Headers.Location!.OriginalString);
        var blocked = await second.GetAsync("/admin/auth/setting");
        Assert.Equal(HttpStatusCode.Redirect, blocked.StatusCode);
        Assert.StartsWith("/admin/auth/login", blocked.Headers.Location!.PathAndQuery);

        Assert.Contains("The code is not correct", await PostCodeAsync(second, Wrong(secret, clock)).ReadBodyAsync());

        // The code used to turn it on is spent: the same time step never works twice.
        Assert.Contains("The code is not correct", await PostCodeAsync(second, Code(secret, clock)).ReadBodyAsync());

        clock.Advance(TimeSpan.FromSeconds(30));
        var ok = await PostCodeAsync(second, Code(secret, clock));
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        Assert.Equal("/admin", ok.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/admin/auth/setting")).StatusCode);

        // A recovery code works once.
        var third = app.Browser();
        await SampleAppFactory.PostLoginAsync(third, "twofa", Password);
        Assert.Equal(HttpStatusCode.Redirect, (await PostCodeAsync(third, codes[0].ToUpperInvariant().Replace("-", " "))).StatusCode);
        Assert.Contains("You signed in with a recovery code. 9 left.", await third.GetStringAsync("/admin/auth/setting"));

        var fourth = app.Browser();
        await SampleAppFactory.PostLoginAsync(fourth, "twofa", Password);
        Assert.Contains("The code is not correct", await PostCodeAsync(fourth, codes[0]).ReadBodyAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await PostCodeAsync(fourth, codes[1])).StatusCode);
    }

    [Fact]
    public async Task Return_url_survives_the_code_step()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = App("Optional", clock);
        await CreateUserAsync(app, "twofa");
        var (secret, _) = await EnrollAsync(await app.LoginAsync("twofa", Password), clock);
        clock.Advance(TimeSpan.FromSeconds(30));

        var client = app.Browser();
        var page = await client.GetStringAsync("/admin/auth/login?returnUrl=%2Fadmin%2Fauth%2Fsetting");
        var login = await client.PostAsync("/admin/auth/login?returnUrl=%2Fadmin%2Fauth%2Fsetting", Form(page, new()
        {
            ["UserName"] = "twofa",
            ["Password"] = Password,
            ["ReturnUrl"] = "/admin/auth/setting",
        }));
        Assert.Equal("/admin/auth/two-factor?returnUrl=%2Fadmin%2Fauth%2Fsetting", login.Headers.Location!.OriginalString);

        var codePage = await client.GetStringAsync(login.Headers.Location.OriginalString);
        var done = await client.PostAsync("/admin/auth/two-factor", Form(codePage, new()
        {
            ["TwoFactorCode"] = Code(secret, clock),
            ["ReturnUrl"] = "/admin/auth/setting",
        }));
        Assert.Equal("/admin/auth/setting", done.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Wrong_codes_count_towards_lockout_and_the_password_does_not_reset_the_count()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = App("Optional", clock, ("SuperAdmin:Auth:MaxFailedAttempts", "3"));
        await CreateUserAsync(app, "twofa");
        var (secret, _) = await EnrollAsync(await app.LoginAsync("twofa", Password), clock);
        clock.Advance(TimeSpan.FromSeconds(30));

        var client = app.Browser();
        await SampleAppFactory.PostLoginAsync(client, "twofa", Password);
        await PostCodeAsync(client, Wrong(secret, clock));
        await PostCodeAsync(client, Wrong(secret, clock));

        // Signing in with the right password again must not clear the two failures.
        await SampleAppFactory.PostLoginAsync(client, "twofa", Password);
        Assert.Contains("locked", await PostCodeAsync(client, Wrong(secret, clock)).ReadBodyAsync());

        // Locked: the right code no longer helps, and the password step is refused.
        var expired = await PostCodeAsync(client, Code(secret, clock));
        Assert.Equal(HttpStatusCode.Redirect, expired.StatusCode);
        Assert.StartsWith("/admin/auth/login", expired.Headers.Location!.OriginalString);
        Assert.Contains("locked", await (await SampleAppFactory.PostLoginAsync(app.Browser(), "twofa", Password)).Content.ReadAsStringAsync());

        clock.Advance(TimeSpan.FromMinutes(16));
        var later = app.Browser();
        await SampleAppFactory.PostLoginAsync(later, "twofa", Password);
        Assert.Equal(HttpStatusCode.Redirect, (await PostCodeAsync(later, Code(secret, clock))).StatusCode);
    }

    [Fact]
    public async Task Required_mode_sends_users_without_it_to_the_setup_page()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = App("Required", clock);

        var client = await app.LoginAsync("admin", "Admin#12345");
        var dashboard = await client.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.Redirect, dashboard.StatusCode);
        Assert.Equal("/admin/auth/setting/two-factor", dashboard.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/admin/api/me")).StatusCode);
        Assert.Contains("Two-factor sign-in is required", await client.GetStringAsync("/admin/auth/setting/two-factor"));

        await EnrollAsync(client, clock);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/api/me")).StatusCode);
    }

    [Fact]
    public async Task A_session_without_a_code_ends_once_the_user_has_two_factor()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = App("Optional", clock);
        await CreateUserAsync(app, "twofa");
        var client = await app.LoginAsync("twofa", Password);

        // As if the user had set it up while Auth:TwoFactor was Off: same security stamp, no code in this session.
        await SetSecretDirectlyAsync(app, "twofa");

        var response = await client.GetAsync("/admin/auth/setting");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/admin/auth/login", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task Off_mode_hides_the_pages_and_asks_only_for_the_password()
    {
        await using var app = App("Off", new FakeTimeProvider(DateTimeOffset.UtcNow));
        await CreateUserAsync(app, "twofa");
        await SetSecretDirectlyAsync(app, "twofa");

        var client = await app.LoginAsync("twofa", Password);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/admin/auth/setting/two-factor")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/auth/setting")).StatusCode);
        Assert.DoesNotContain("href=\"/admin/auth/setting/two-factor\"", await client.GetStringAsync("/admin/auth/setting"));
    }

    [Fact]
    public async Task Turning_it_off_and_new_recovery_codes_need_the_password()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = App("Optional", clock);
        await CreateUserAsync(app, "twofa");
        var client = await app.LoginAsync("twofa", Password);
        var (_, codes) = await EnrollAsync(client, clock);

        Assert.Contains("The password is not correct", await PostSettingAsync(client, "RecoveryCodes", "wrong").ReadBodyAsync());
        var fresh = RecoveryCodes(await PostSettingAsync(client, "RecoveryCodes", Password).ReadBodyAsync());
        Assert.Equal(TwoFactorService.RecoveryCodeCount, fresh.Count);
        Assert.Empty(fresh.Intersect(codes));

        var other = app.Browser();
        await SampleAppFactory.PostLoginAsync(other, "twofa", Password);
        Assert.Contains("The code is not correct", await PostCodeAsync(other, codes[0]).ReadBodyAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await PostCodeAsync(other, fresh[0])).StatusCode);

        Assert.Contains("The password is not correct", await PostSettingAsync(client, "Disable", "wrong").ReadBodyAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await PostSettingAsync(client, "Disable", Password)).StatusCode);

        // Off again: this browser stays signed in, the other one was signed out, and the password is enough.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/auth/setting")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await other.GetAsync("/admin/auth/setting")).StatusCode);
        var login = await SampleAppFactory.PostLoginAsync(app.Browser(), "twofa", Password);
        Assert.Equal("/admin", login.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task An_administrator_reset_signs_the_user_out_and_removes_the_code_step()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = App("Optional", clock);
        await CreateUserAsync(app, "twofa");
        var client = await app.LoginAsync("twofa", Password);
        await EnrollAsync(client, clock);

        var admin = await app.LoginAsync("admin", "Admin#12345");
        var id = await UserIdAsync(app, "twofa");
        var details = await admin.GetStringAsync($"/admin/auth/users/details/{id}");
        Assert.Contains("Reset two-factor", details);
        var reset = await admin.PostAsync($"/admin/auth/users/details/{id}?handler=ResetTwoFactor", Form(details, new()));
        Assert.Equal(HttpStatusCode.Redirect, reset.StatusCode);

        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/admin/auth/setting")).StatusCode);
        var login = await SampleAppFactory.PostLoginAsync(app.Browser(), "twofa", Password);
        Assert.Equal("/admin", login.Headers.Location!.OriginalString);
        Assert.DoesNotContain("Reset two-factor", await admin.GetStringAsync($"/admin/auth/users/details/{id}"));
    }

    [Fact]
    public async Task Command_line_reset_turns_it_off()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = App("Optional", clock);
        await CreateUserAsync(app, "twofa");
        await EnrollAsync(await app.LoginAsync("twofa", Password), clock);

        Assert.True(await SuperAdminCommands.RunAsync(app.Services, new[] { "superadmin", "reset-2fa", "--user", "TWOFA" }, CancellationToken.None));
        using var scope = app.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>().Users.SingleAsync(u => u.UserName == "twofa");
        Assert.False(user.TwoFactorEnabled);
        Assert.Null(user.TwoFactorRecoveryCodes);
    }

    [Fact]
    public async Task Secrets_are_encrypted_and_recovery_codes_hashed_in_the_database()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = App("Optional", clock);
        await CreateUserAsync(app, "twofa");
        var (secret, codes) = await EnrollAsync(await app.LoginAsync("twofa", Password), clock);

        using var scope = app.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>().Users.AsNoTracking().SingleAsync(u => u.UserName == "twofa");
        Assert.DoesNotContain(secret, user.TwoFactorSecret);
        Assert.All(codes, c => Assert.DoesNotContain(c.Replace("-", ""), user.TwoFactorRecoveryCodes));
        Assert.Equal(TwoFactorService.RecoveryCodeCount, user.TwoFactorRecoveryCodes!.Split(';').Length);
    }

    [Fact]
    public async Task Required_mode_without_the_account_pages_fails_at_startup()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>
        {
            ["SuperAdmin:Auth:TwoFactor"] = "Required",
            ["SuperAdmin:UI:Pages"] = "Management",
        });
        var error = Assert.ThrowsAny<Exception>(() => app.Browser());
        Assert.Contains("SuperAdmin:Auth:TwoFactor", error.ToString());
    }

    private static ConfiguredAppFactory App(string mode, FakeTimeProvider clock, params (string Key, string Value)[] extra)
    {
        var settings = new Dictionary<string, string?> { ["SuperAdmin:Auth:TwoFactor"] = mode };
        foreach (var (key, value) in extra)
        {
            settings[key] = value;
        }

        return new ConfiguredAppFactory(settings, s => s.AddSingleton<TimeProvider>(clock));
    }

    private static async Task CreateUserAsync(SampleAppFactory app, string userName)
    {
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<UserAdminService>().CreateAsync(AccessSnapshot.System, new UserInput
        {
            UserName = userName, DisplayName = userName, Password = Password,
        });
    }

    private static async Task<int> UserIdAsync(SampleAppFactory app, string userName)
    {
        using var scope = app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>().Users.SingleAsync(u => u.UserName == userName)).Id;
    }

    /// <summary>Stores a secret without the service, so the security stamp stays the same.</summary>
    private static async Task SetSecretDirectlyAsync(SampleAppFactory app, string userName)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>();
        var user = await db.Users.SingleAsync(u => u.UserName == userName);
        user.TwoFactorSecret = "not-a-real-secret";
        await db.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<IRbacCache>().InvalidateAsync();
    }

    /// <summary>Turns two-factor sign-in on through the setup page. Returns the secret and the recovery codes.</summary>
    private static async Task<(string Secret, List<string> Codes)> EnrollAsync(HttpClient client, FakeTimeProvider clock)
    {
        var page = await client.GetStringAsync("/admin/auth/setting/two-factor");
        Assert.Contains("<svg", page);
        var secret = Regex.Match(page, "data-sa-secret>([A-Z2-7 ]+)<").Groups[1].Value.Replace(" ", "");
        var token = Regex.Match(page, "name=\"SetupToken\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(secret);
        Assert.NotEmpty(token);

        var wrong = await client.PostAsync("/admin/auth/setting/two-factor?handler=Enable", Form(page, new()
        {
            ["SetupToken"] = token,
            ["TwoFactorCode"] = Wrong(secret, clock),
        }));
        var retry = await wrong.Content.ReadAsStringAsync();
        Assert.Contains("The code is not correct", retry);
        Assert.Contains(string.Join(" ", secret.Chunk(4).Select(c => new string(c))), retry); // same secret after a typo

        var response = await client.PostAsync("/admin/auth/setting/two-factor?handler=Enable", Form(retry, new()
        {
            ["SetupToken"] = token,
            ["TwoFactorCode"] = Code(secret, clock),
        }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (secret, RecoveryCodes(await response.Content.ReadAsStringAsync()));
    }

    private static List<string> RecoveryCodes(string html) =>
        Regex.Matches(html, "<li class=\"col\">([a-z0-9-]+)</li>").Select(m => m.Groups[1].Value).ToList();

    /// <summary>Posts a code from the code page, or returns the redirect when there is no pending password step.</summary>
    private static async Task<HttpResponseMessage> PostCodeAsync(HttpClient client, string code)
    {
        var get = await client.GetAsync("/admin/auth/two-factor");
        if (get.StatusCode != HttpStatusCode.OK)
        {
            return get;
        }

        var page = await get.Content.ReadAsStringAsync();
        return await client.PostAsync("/admin/auth/two-factor", Form(page, new() { ["TwoFactorCode"] = code }));
    }

    private static async Task<HttpResponseMessage> PostSettingAsync(HttpClient client, string handler, string password)
    {
        var page = await client.GetStringAsync("/admin/auth/setting/two-factor");
        return await client.PostAsync($"/admin/auth/setting/two-factor?handler={handler}", Form(page, new() { ["CurrentPassword"] = password }));
    }

    private static FormUrlEncodedContent Form(string page, Dictionary<string, string> fields)
    {
        fields["__RequestVerificationToken"] = SampleAppFactory.Token(page);
        return new FormUrlEncodedContent(fields);
    }

    private static string Code(string secret, FakeTimeProvider clock) =>
        Totp.Compute(Base32.Decode(secret), Totp.StepAt(clock.GetUtcNow()));

    /// <summary>A 6-digit code that matches none of the accepted steps.</summary>
    private static string Wrong(string secret, FakeTimeProvider clock)
    {
        var key = Base32.Decode(secret);
        var step = Totp.StepAt(clock.GetUtcNow());
        var valid = new[] { step - 1, step, step + 1 }.Select(s => Totp.Compute(key, s)).ToHashSet();
        return Enumerable.Range(0, 10).Select(i => new string((char)('0' + i), 6)).First(c => !valid.Contains(c));
    }
}

internal static class ResponseExtensions
{
    public static async Task<string> ReadBodyAsync(this Task<HttpResponseMessage> response) =>
        await (await response).Content.ReadAsStringAsync();
}
