using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Management;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Templates;

/// <summary>The looks of the panel. The one an admin activates applies to every admin, on every instance.</summary>
public sealed class IndexModel : SuperAdminPageModel
{
    private readonly IPanelSettings _settings;

    public IndexModel(IPanelSettings settings, SuperAdminTemplates templates)
    {
        _settings = settings;
        Templates = templates;
    }

    public SuperAdminTemplates Templates { get; }

    public PanelSettings Settings { get; private set; } = default!;

    public async Task OnGetAsync() => Settings = await _settings.GetAsync(HttpContext.RequestAborted);

    public Task<IActionResult> OnPostActivateAsync(string? name) => SaveAsync(name);

    public Task<IActionResult> OnPostResetAsync() => SaveAsync(null);

    private async Task<IActionResult> SaveAsync(string? name)
    {
        try
        {
            await _settings.SaveTemplateAsync(await GetActorAsync(), name, HttpContext.RequestAborted);
            FlashSuccess(name is null
                ? $"The panel uses the default template, {Templates.Resolve(Templates.DefaultName).DisplayName}, again."
                : $"The panel uses {Templates.Resolve(name).DisplayName} now.");
        }
        catch (SuperAdminValidationException ex)
        {
            FlashError(ex.Message);
        }

        return RedirectToPage();
    }
}
