using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Management;
using SuperAdmin.Rbac.Menu;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Menu;

public sealed class IndexModel : SuperAdminPageModel
{
    private readonly IMenuService _menu;
    private readonly MenuAdminService _admin;
    private readonly RoleAdminService _roles;
    private readonly SuperAdminQueries _queries;
    private Dictionary<int, string> _roleNames = new();
    private Dictionary<int, string> _permissionSlugs = new();

    public IndexModel(IMenuService menu, MenuAdminService admin, RoleAdminService roles, SuperAdminQueries queries)
    {
        _menu = menu;
        _admin = admin;
        _roles = roles;
        _queries = queries;
    }

    public IReadOnlyList<(MenuNode Node, int Depth)> Items { get; private set; } = Array.Empty<(MenuNode, int)>();

    public string RoleName(int id) => _roleNames.TryGetValue(id, out var name) ? name : "#" + id;

    public string PermissionSlug(int id) => _permissionSlugs.TryGetValue(id, out var slug) ? slug : "#" + id;

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        Items = MenuNode.Flatten(await _menu.GetFullTreeAsync(ct)).ToList();
        _roleNames = (await _roles.AllAsync(ct)).ToDictionary(r => r.Id, r => r.Name);
        _permissionSlugs = (await _queries.AllPermissionsAsync(ct)).ToDictionary(p => p.Id, p => p.Slug);
    }

    public async Task<IActionResult> OnPostMoveAsync(int id, bool up)
    {
        await RunAsync(async actor => await _admin.MoveAsync(actor, id, up, HttpContext.RequestAborted), null);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostActiveAsync(int id, bool active)
    {
        await RunAsync(async actor =>
        {
            var ct = HttpContext.RequestAborted;
            var item = await _admin.SetActiveAsync(actor, id, active, ct);
            if (active)
            {
                FlashSuccess($"\"{item.Title}\" is shown in the menu.");
                return;
            }

            var page = HttpContext.Request.Path.Value!;
            var hidden = MenuNode.Flatten(await _menu.GetFullTreeAsync(ct)).Where(x => x.Node.Id == id).Select(x => x.Node);
            var hidesThisPage = MenuNode.Flatten(hidden)
                .Any(x => string.Equals(x.Node.Url?.TrimEnd('/'), page.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
            FlashSuccess(hidesThisPage
                ? $"\"{item.Title}\" is hidden, and with it the link to this page. Open {Url.Content("~" + page)} to show it again."
                : $"\"{item.Title}\" is hidden from the menu for everyone.");
        }, null);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        await RunAsync(async actor =>
        {
            var count = await _admin.DeleteAsync(actor, id, HttpContext.RequestAborted);
            FlashSuccess(count == 1 ? "Menu item deleted." : $"{count} menu items deleted.");
        }, null);
        return RedirectToPage();
    }

    private async Task RunAsync(Func<Authorization.AccessSnapshot, Task> action, string? success)
    {
        try
        {
            await action(await GetActorAsync());
            if (success is not null)
            {
                FlashSuccess(success);
            }
        }
        catch (SuperAdminValidationException ex)
        {
            FlashError(ex.Message);
        }
    }
}
