using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Management;
using SuperAdmin.Rbac.Menu;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Roles;

public sealed class EditModel : SuperAdminPageModel
{
    private readonly RoleAdminService _roles;
    private readonly SuperAdminQueries _queries;
    private readonly IMenuService _menu;

    public EditModel(RoleAdminService roles, SuperAdminQueries queries, IMenuService menu)
    {
        _roles = roles;
        _queries = queries;
        _menu = menu;
    }

    [BindProperty]
    public RoleInput Input { get; set; } = new();

    public int? Id { get; private set; }
    public bool IsSystem { get; private set; }
    public bool ActorIsSuperAdmin { get; private set; }
    public IReadOnlyList<SaPermission> AllPermissions { get; private set; } = Array.Empty<SaPermission>();
    public IReadOnlyList<(MenuNode Node, int Depth)> MenuItems { get; private set; } = Array.Empty<(MenuNode, int)>();

    public async Task<IActionResult> OnGetAsync(int? id)
    {
        Id = id;
        if (id is int roleId)
        {
            var role = await _roles.GetAsync(roleId, HttpContext.RequestAborted);
            if (role is null)
            {
                return NotFound();
            }

            if (!(await _roles.RulesForAsync(await GetActorAsync(), HttpContext.RequestAborted)).CanManageRole(role))
            {
                return Forbid(SuperAdminDefaults.Scheme);
            }

            IsSystem = role.IsSystem;
            Input = new RoleInput
            {
                Name = role.Name,
                Slug = role.Slug,
                Description = role.Description,
                IsSuperAdmin = role.IsSuperAdmin,
                Level = role.Level,
                PermissionIds = role.Permissions.Select(p => p.PermissionId).ToList(),
                MenuIds = role.Menus.Select(m => m.MenuId).ToList(),
            };
        }

        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int? id)
    {
        Id = id;
        if (ModelState.IsValid)
        {
            try
            {
                var actor = await GetActorAsync();
                if (id is int roleId)
                {
                    await _roles.UpdateAsync(actor, roleId, Input, HttpContext.RequestAborted);
                }
                else
                {
                    await _roles.CreateAsync(actor, Input, HttpContext.RequestAborted);
                }

                FlashSuccess("Role saved. Changes apply on the next request of each user.");
                return RedirectToPage("/Auth/Roles/Index", new { area = SuperAdminDefaults.Area });
            }
            catch (SuperAdminValidationException ex)
            {
                ModelState.AddModelError(string.Empty, ex.Message);
            }
        }

        if (id is int existing)
        {
            IsSystem = (await _roles.GetAsync(existing, HttpContext.RequestAborted))?.IsSystem ?? false;
        }

        await LoadAsync();
        return Page();
    }

    private async Task LoadAsync()
    {
        ActorIsSuperAdmin = (await GetActorAsync()).IsSuperAdmin;
        AllPermissions = await _queries.AllPermissionsAsync(HttpContext.RequestAborted);
        MenuItems = MenuNode.Flatten(await _menu.GetFullTreeAsync(HttpContext.RequestAborted)).ToList();
    }
}
