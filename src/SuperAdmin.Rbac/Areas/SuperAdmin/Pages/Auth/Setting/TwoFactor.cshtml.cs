using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authentication;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Setting;

/// <summary>Turns two-factor sign-in on or off for the signed-in user, and replaces recovery codes.</summary>
[SkipUrlPermission]
public sealed class TwoFactorModel : SuperAdminPageModel
{
    private readonly TwoFactorService _twoFactor;
    private readonly SuperAdminOptions _options;

    public TwoFactorModel(TwoFactorService twoFactor, IOptions<SuperAdminOptions> options)
    {
        _twoFactor = twoFactor;
        _options = options.Value;
    }

    [BindProperty]
    public string TwoFactorCode { get; set; } = "";

    [BindProperty]
    public string SetupToken { get; set; } = "";

    [BindProperty]
    public string CurrentPassword { get; set; } = "";

    public bool Enabled { get; private set; }

    public bool Required => _twoFactor.Mode == TwoFactorMode.Required;

    public int RecoveryCodesLeft { get; private set; }

    /// <summary>QR code and key while two-factor sign-in is off.</summary>
    public TwoFactorSetup? Setup { get; private set; }

    /// <summary>Shown once, right after they were made.</summary>
    public IReadOnlyList<string>? NewRecoveryCodes { get; private set; }

    public string Dashboard => Url.Content("~" + new SuperAdminPaths(_options).Dashboard);

    public async Task<IActionResult> OnGetAsync()
    {
        if (!_twoFactor.IsAvailable)
        {
            return NotFound();
        }

        await LoadAsync(null);
        return Page();
    }

    public async Task<IActionResult> OnPostEnableAsync()
    {
        if (!_twoFactor.IsAvailable)
        {
            return NotFound();
        }

        var me = await GetActorAsync();
        try
        {
            NewRecoveryCodes = await _twoFactor.EnableAsync(HttpContext, me.UserId, SetupToken, TwoFactorCode);
        }
        catch (SuperAdminValidationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
        }

        TwoFactorCode = "";
        await LoadAsync(SetupToken);
        return Page();
    }

    public async Task<IActionResult> OnPostRecoveryCodesAsync()
    {
        if (!_twoFactor.IsAvailable)
        {
            return NotFound();
        }

        var me = await GetActorAsync();
        try
        {
            NewRecoveryCodes = await _twoFactor.RegenerateRecoveryCodesAsync(HttpContext, me.UserId, CurrentPassword);
        }
        catch (SuperAdminValidationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
        }

        CurrentPassword = "";
        await LoadAsync(null);
        return Page();
    }

    public async Task<IActionResult> OnPostDisableAsync()
    {
        if (!_twoFactor.IsAvailable)
        {
            return NotFound();
        }

        var me = await GetActorAsync();
        try
        {
            await _twoFactor.DisableAsync(HttpContext, me.UserId, CurrentPassword);
            FlashSuccess(Required
                ? "Two-factor sign-in is off. It is required here: set it up again with your new phone."
                : "Two-factor sign-in is off. Your other sessions were signed out.");
            return RedirectToPage();
        }
        catch (SuperAdminValidationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            CurrentPassword = "";
            await LoadAsync(null);
            return Page();
        }
    }

    private async Task LoadAsync(string? setupToken)
    {
        var me = await GetActorAsync();
        var status = await _twoFactor.GetStatusAsync(me.UserId, HttpContext.RequestAborted);
        Enabled = status.Enabled;
        RecoveryCodesLeft = status.RecoveryCodesLeft;
        if (!Enabled)
        {
            Setup = _twoFactor.ResumeSetup(me, setupToken) ?? _twoFactor.BeginSetup(me);
            SetupToken = Setup.SetupToken;
        }
    }
}
