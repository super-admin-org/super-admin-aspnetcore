using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Authentication;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Setting;

/// <summary>Every signed-in admin user can edit their own profile.</summary>
[SkipUrlPermission]
public sealed class IndexModel : SuperAdminPageModel
{
    private readonly UserAdminService _users;

    public IndexModel(UserAdminService users, TwoFactorService twoFactor)
    {
        _users = users;
        TwoFactorAvailable = twoFactor.IsAvailable;
    }

    public bool TwoFactorAvailable { get; }

    [BindProperty]
    public ProfileInput Input { get; set; } = new();

    public string UserName { get; private set; } = "";

    public async Task OnGetAsync()
    {
        var me = await GetActorAsync();
        UserName = me.UserName;
        Input = new ProfileInput { DisplayName = me.DisplayName, Email = me.Email, AvatarUrl = me.AvatarUrl };
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var me = await GetActorAsync();
        UserName = me.UserName;
        if (!ModelState.IsValid)
        {
            return Page();
        }

        try
        {
            await _users.UpdateProfileAsync(me, Input, HttpContext.RequestAborted);
            FlashSuccess("Profile saved.");
            return RedirectToPage();
        }
        catch (SuperAdminValidationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return Page();
        }
    }
}
