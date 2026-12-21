using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authentication;
using SuperAdmin.Rbac.Authorization;

namespace SuperAdmin.Rbac.UI.Pages.Auth;

[AllowAnonymous]
public sealed class LoginModel : SuperAdminPageModel
{
    private readonly LoginService _login;

    public LoginModel(LoginService login, IOptions<SuperAdminOptions> options)
    {
        _login = login;
        Options = options.Value;
    }

    public SuperAdminOptions Options { get; }

    [BindProperty]
    public string UserName { get; set; } = "";

    [BindProperty]
    public string Password { get; set; } = "";

    [BindProperty]
    public bool RememberMe { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public string? Error { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var auth = await HttpContext.AuthenticateAsync(SuperAdminDefaults.Scheme);
        if (!auth.Succeeded)
        {
            return Page();
        }

        // A cookie is only a session if the user is still active and the security stamp matches.
        // Otherwise (force logout, deactivation, password change elsewhere) drop it and show the form,
        // instead of bouncing to the dashboard and losing the return URL.
        var access = HttpContext.RequestServices.GetRequiredService<IAccessService>();
        if (await access.ResolveAsync(auth.Principal, HttpContext.RequestAborted) is null)
        {
            await HttpContext.SignOutAsync(SuperAdminDefaults.Scheme);
            return Page();
        }

        return !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl)
            ? LocalRedirect(ReturnUrl)
            : Redirect(Url.Content("~" + new SuperAdminPaths(Options).Dashboard));
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var result = await _login.SignInAsync(HttpContext, UserName, Password, RememberMe);
        Password = "";

        switch (result.Status)
        {
            case LoginStatus.Success:
                var paths = new SuperAdminPaths(Options);
                if (result.MustChangePassword)
                {
                    return Redirect(Url.Content("~" + paths.ChangePassword));
                }

                return !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl)
                    ? LocalRedirect(ReturnUrl)
                    : Redirect(Url.Content("~" + paths.Dashboard));

            case LoginStatus.RequiresTwoFactor:
                var target = Url.Content("~" + new SuperAdminPaths(Options).TwoFactor);
                return Redirect(!string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl)
                    ? target + "?returnUrl=" + Uri.EscapeDataString(ReturnUrl)
                    : target);

            case LoginStatus.LockedOut:
                Error = "Too many failed attempts. The account is locked for a while. Try again later.";
                break;

            case LoginStatus.TooManyRequests:
                Error = "Too many login attempts. Wait a minute and try again.";
                Response.StatusCode = StatusCodes.Status429TooManyRequests;
                break;

            default:
                Error = "These credentials do not match our records.";
                break;
        }

        return Page();
    }
}
