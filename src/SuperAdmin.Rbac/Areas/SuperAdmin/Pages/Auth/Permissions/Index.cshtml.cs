using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Permissions;

public sealed class IndexModel : SuperAdminPageModel
{
    private readonly PermissionAdminService _permissions;

    public IndexModel(PermissionAdminService permissions) => _permissions = permissions;

    [BindProperty(SupportsGet = true, Name = "q")]
    public string? Q { get; set; }

    [BindProperty(SupportsGet = true, Name = "group")]
    public string? Group { get; set; }

    public IReadOnlyList<SaPermission> Permissions { get; private set; } = Array.Empty<SaPermission>();
    public IReadOnlyList<string> Groups { get; private set; } = Array.Empty<string>();

    public async Task OnGetAsync()
    {
        Permissions = await _permissions.ListAsync(Q, Group, HttpContext.RequestAborted);
        Groups = await _permissions.GroupsAsync(HttpContext.RequestAborted);
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        try
        {
            await _permissions.DeleteAsync(await GetActorAsync(), id, HttpContext.RequestAborted);
            FlashSuccess("Permission deleted.");
        }
        catch (SuperAdminValidationException ex)
        {
            FlashError(ex.Message);
        }

        return RedirectToPage();
    }
}
