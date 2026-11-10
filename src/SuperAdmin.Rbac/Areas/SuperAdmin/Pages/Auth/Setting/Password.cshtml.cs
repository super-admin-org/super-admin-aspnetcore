using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authentication;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Setting;

[SkipUrlPermission]
public sealed class PasswordModel : SuperAdminPageModel
{
    private readonly LoginService _login;
    private readonly SuperAdminOptions _options;

    public PasswordModel(LoginService login, IOptions<SuperAdminOptions> options)
    {
        _login = login;
        _options = options.Value;
    }

    [BindProperty]
    public string CurrentPassword { get; set; } = "";

    [BindProperty]
    public string NewPassword { get; set; } = "";

    [BindProperty]
    public string ConfirmPassword { get; set; } = "";

    public bool Forced { get; private set; }

    public int MinLength => _options.Auth.PasswordMinLength;

    public async Task OnGetAsync() => Forced = (await GetActorAsync()).MustChangePassword;

    public async Task<IActionResult> OnPostAsync()
    {
        var me = await GetActorAsync();
        Forced = me.MustChangePassword;
        try
        {
            await _login.ChangePasswordAsync(HttpContext, me.UserId, CurrentPassword, NewPassword, ConfirmPassword);
            FlashSuccess("Password changed. Your other sessions were signed out.");
            return Redirect(Url.Content("~" + new SuperAdminPaths(_options).Dashboard));
        }
        catch (SuperAdminValidationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return Page();
        }
    }
}
