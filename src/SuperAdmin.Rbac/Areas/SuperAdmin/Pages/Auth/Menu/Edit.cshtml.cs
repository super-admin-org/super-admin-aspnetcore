using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Management;
using SuperAdmin.Rbac.Menu;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Menu;

public sealed class EditModel : SuperAdminPageModel
{
    private readonly MenuAdminService _admin;
    private readonly IMenuService _menu;
    private readonly RoleAdminService _roles;
    private readonly SuperAdminQueries _queries;

    public EditModel(MenuAdminService admin, IMenuService menu, RoleAdminService roles, SuperAdminQueries queries)
    {
        _admin = admin;
        _menu = menu;
        _roles = roles;
        _queries = queries;
    }

    [BindProperty]
    public MenuInput Input { get; set; } = new();

    public int? Id { get; private set; }
    public IReadOnlyList<(MenuNode Node, int Depth)> ParentOptions { get; private set; } = Array.Empty<(MenuNode, int)>();
    public IReadOnlyList<SaRole> Roles { get; private set; } = Array.Empty<SaRole>();
    public IReadOnlyList<SaPermission> Permissions { get; private set; } = Array.Empty<SaPermission>();

    /// <summary>Prefill from the Routes page: <c>?url=/admin/posts&amp;title=Posts</c>.</summary>
    public async Task<IActionResult> OnGetAsync(int? id, string? url, string? title, int? parentId)
    {
        Id = id;
        if (id is int menuId)
        {
            var menu = await _admin.GetAsync(menuId, HttpContext.RequestAborted);
            if (menu is null)
            {
                return NotFound();
            }

            Input = new MenuInput
            {
                ParentId = menu.ParentId,
                Title = menu.Title,
                Icon = menu.Icon,
                Url = menu.Url,
                Target = menu.Target,
                PermissionId = menu.PermissionId,
                CheckUrlAccess = menu.CheckUrlAccess,
                IsActive = menu.IsActive,
                SortOrder = menu.SortOrder,
                RoleIds = menu.Roles.Select(r => r.RoleId).ToList(),
            };
        }
        else
        {
            Input = new MenuInput { Url = url, Title = title ?? "", ParentId = parentId };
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
                if (id is int menuId)
                {
                    await _admin.UpdateAsync(actor, menuId, Input, HttpContext.RequestAborted);
                }
                else
                {
                    await _admin.CreateAsync(actor, Input, HttpContext.RequestAborted);
                }

                FlashSuccess("Menu item saved.");
                return RedirectToPage("/Auth/Menu/Index", new { area = SuperAdminDefaults.Area });
            }
            catch (SuperAdminValidationException ex)
            {
                ModelState.AddModelError(string.Empty, ex.Message);
            }
        }

        await LoadAsync();
        return Page();
    }

    private async Task LoadAsync()
    {
        var ct = HttpContext.RequestAborted;
        var all = MenuNode.Flatten(await _menu.GetFullTreeAsync(ct)).ToList();

        // A node cannot become a child of itself or of its descendants.
        var excluded = new HashSet<int>();
        if (Id is int self)
        {
            var start = all.FindIndex(x => x.Node.Id == self);
            if (start >= 0)
            {
                var depth = all[start].Depth;
                excluded.Add(self);
                for (var i = start + 1; i < all.Count && all[i].Depth > depth; i++)
                {
                    excluded.Add(all[i].Node.Id);
                }
            }
        }

        ParentOptions = all.Where(x => !excluded.Contains(x.Node.Id)).ToList();
        Roles = await _roles.AllAsync(ct);
        Permissions = await _queries.AllPermissionsAsync(ct);
    }
}
