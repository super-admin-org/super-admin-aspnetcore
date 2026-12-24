using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Hierarchy;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Roles;

public sealed class IndexModel : SuperAdminPageModel
{
    private readonly RoleAdminService _roles;
    private HierarchyRules? _rules;

    public IndexModel(RoleAdminService roles) => _roles = roles;

    public IReadOnlyList<RoleListItem> Roles { get; private set; } = Array.Empty<RoleListItem>();

    public async Task OnGetAsync()
    {
        _rules = await _roles.RulesForAsync(await GetActorAsync(), HttpContext.RequestAborted);
        Roles = await _roles.ListAsync(HttpContext.RequestAborted);
    }

    public bool CanManage(RoleListItem role) => _rules!.CanManageRole(role.IsSuperAdmin, role.Level);

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        try
        {
            await _roles.DeleteAsync(await GetActorAsync(), id, HttpContext.RequestAborted);
            FlashSuccess("Role deleted.");
        }
        catch (SuperAdminValidationException ex)
        {
            FlashError(ex.Message);
        }

        return RedirectToPage();
    }
}
