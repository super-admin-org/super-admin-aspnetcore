using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authentication;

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
        return auth.Succeeded ? Redirect(Url.Content("~" + new SuperAdminPaths(Options).Dashboard)) : Page();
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
