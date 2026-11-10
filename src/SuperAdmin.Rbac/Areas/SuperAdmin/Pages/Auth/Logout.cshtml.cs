using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authentication;
using SuperAdmin.Rbac.Authorization;

namespace SuperAdmin.Rbac.UI.Pages.Auth;

/// <summary>Logout is POST-only (with antiforgery). A GET does not sign out.</summary>
[SkipUrlPermission]
public sealed class LogoutModel : SuperAdminPageModel
{
    private readonly LoginService _login;
    private readonly SuperAdminPaths _paths;

    public LogoutModel(LoginService login, IOptions<SuperAdminOptions> options)
    {
        _login = login;
        _paths = new SuperAdminPaths(options.Value);
    }

    public IActionResult OnGet() => Redirect(Url.Content("~" + _paths.Dashboard));

    public async Task<IActionResult> OnPostAsync()
    {
        await _login.SignOutAsync(HttpContext);
        return Redirect(Url.Content("~" + _paths.Login));
    }
}
