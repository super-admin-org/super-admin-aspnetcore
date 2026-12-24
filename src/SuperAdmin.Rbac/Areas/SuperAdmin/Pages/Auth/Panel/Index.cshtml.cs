using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Manuals;
using SuperAdmin.Rbac.Management;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Panel;

/// <summary>Settings of the whole panel. Each choice left on "Default" keeps the value of the configuration.</summary>
public sealed class IndexModel : SuperAdminPageModel
{
    private readonly IPanelSettings _settings;
    private readonly SuperAdminOptions _options;

    public IndexModel(IPanelSettings settings, IPageManuals manuals, IOptionsSnapshot<SuperAdminOptions> options)
    {
        _settings = settings;
        _options = options.Value;
        ManualPages = manuals.Pages;
    }

    [BindProperty]
    public PanelSettingsInput Input { get; set; } = new();

    public string DefaultTitle => _options.Title;

    /// <summary>False when the application turned the account pages off: they hold the code and setup pages.</summary>
    public bool TwoFactorPossible => _options.UI.EffectivePages.HasFlag(SuperAdminPages.Account);

    public IReadOnlyList<ManualPage> ManualPages { get; }

    public IEnumerable<SelectListItem> TwoFactorChoices => Choices(
        _options.Auth.TwoFactor,
        (TwoFactorMode.Off, "Off: never ask for a code"),
        (TwoFactorMode.Optional, "Optional: ask the admins who turned it on"),
        (TwoFactorMode.Required, "Required: every admin must set it up"));

    public IEnumerable<SelectListItem> OperationLogChoices => Choices(
        !_options.OperationLog.Enabled ? OperationLogCoverage.Off : OperationLogCoverage.Changes,
        (OperationLogCoverage.All, "All: every page and every change"),
        (OperationLogCoverage.Changes, "Changes: only what saves or deletes something"),
        (OperationLogCoverage.Off, "Off: nothing"));

    public IEnumerable<SelectListItem> ManualChoices => Choices(
        _options.Manual.Show,
        (true, "Show: every page has its manual"),
        (false, "Hide: no page shows a manual"));

    public IEnumerable<SelectListItem> PanelManualChoices => Choices(_options.Manual.ShowPanel, (true, "Show"), (false, "Hide"));

    public IEnumerable<SelectListItem> ProjectManualChoices => Choices(_options.Manual.ShowProject, (true, "Show"), (false, "Hide"));

    public IEnumerable<SelectListItem> ManualLanguageChoices => Choices(
        _options.Manual.Language,
        (ManualLanguage.English, "English"),
        (ManualLanguage.Bangla, "Bangla (বাংলা)"),
        (ManualLanguage.Both, "Both: English, then Bangla"));

    public async Task OnGetAsync() => Input = await _settings.GetStoredAsync(HttpContext.RequestAborted);

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        // Only pages that have a manual: a page may have gone since the form was opened.
        Input.HiddenManuals = Input.HiddenManuals
            .Where(key => ManualPages.Any(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        try
        {
            await _settings.SaveAsync(await GetActorAsync(), Input, HttpContext.RequestAborted);
            FlashSuccess("Panel settings saved.");
            return RedirectToPage();
        }
        catch (SuperAdminValidationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return Page();
        }
    }

    private static IEnumerable<SelectListItem> Choices<T>(T fallback, params (T Value, string Label)[] choices) where T : notnull
    {
        var name = choices.First(c => c.Value.Equals(fallback)).Label.Split(':')[0];
        yield return new SelectListItem($"Default ({name})", "");
        foreach (var (value, label) in choices)
        {
            yield return new SelectListItem(label, value.ToString());
        }
    }
}
