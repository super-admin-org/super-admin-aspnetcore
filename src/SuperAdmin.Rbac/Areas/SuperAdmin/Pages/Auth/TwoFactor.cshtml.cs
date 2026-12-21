using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authentication;

namespace SuperAdmin.Rbac.UI.Pages.Auth;

/// <summary>Second sign-in step: the code from the authenticator app, or a recovery code.</summary>
[AllowAnonymous]
public sealed class TwoFactorModel : SuperAdminPageModel
{
    private readonly LoginService _login;

    public TwoFactorModel(LoginService login, IOptions<SuperAdminOptions> options)
    {
        _login = login;
        Options = options.Value;
    }

    public SuperAdminOptions Options { get; }

    [BindProperty]
    public string TwoFactorCode { get; set; } = "";

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public string? Error { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var pending = await HttpContext.AuthenticateAsync(SuperAdminDefaults.TwoFactorScheme);
        return pending.Succeeded ? Page() : RedirectToLogin();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var result = await _login.CompleteTwoFactorAsync(HttpContext, TwoFactorCode);
        TwoFactorCode = "";

        switch (result.Status)
        {
            case LoginStatus.Success:
                if (result.RecoveryCodesLeft is { } left)
                {
                    var message = $"You signed in with a recovery code. {left} left. Create new codes under Settings, Two-factor sign-in.";
                    if (left <= 3)
                    {
                        FlashError(message);
                    }
                    else
                    {
                        FlashSuccess(message);
                    }
                }

                var paths = new SuperAdminPaths(Options);
                if (result.MustChangePassword)
                {
                    return Redirect(Url.Content("~" + paths.ChangePassword));
                }

                return !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl)
                    ? LocalRedirect(ReturnUrl)
                    : Redirect(Url.Content("~" + paths.Dashboard));

            case LoginStatus.TwoFactorExpired:
                return RedirectToLogin();

            case LoginStatus.LockedOut:
                Error = "Too many failed attempts. The account is locked for a while. Try again later.";
                break;

            case LoginStatus.TooManyRequests:
                Error = "Too many login attempts. Wait a minute and try again.";
                Response.StatusCode = StatusCodes.Status429TooManyRequests;
                break;

            default:
                Error = "The code is not correct.";
                break;
        }

        return Page();
    }

    private IActionResult RedirectToLogin()
    {
        var login = Url.Content("~" + new SuperAdminPaths(Options).Login);
        return Redirect(!string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl)
            ? login + "?returnUrl=" + Uri.EscapeDataString(ReturnUrl)
            : login);
    }
}
