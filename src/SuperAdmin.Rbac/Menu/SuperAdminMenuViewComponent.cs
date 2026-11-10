using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Authorization;

namespace SuperAdmin.Rbac.Menu;

/// <summary>
/// Renders the sidebar menu for the signed-in admin user:
/// <c>@await Component.InvokeAsync("SuperAdminMenu")</c> or <c>&lt;vc:super-admin-menu /&gt;</c>.
/// Override the markup with <c>/Views/Shared/Components/SuperAdminMenu/Default.cshtml</c> in your app.
/// </summary>
[ViewComponent(Name = "SuperAdminMenu")]
public sealed class SuperAdminMenuViewComponent : ViewComponent
{
    private readonly ICurrentAdmin _admin;
    private readonly IMenuService _menu;

    public SuperAdminMenuViewComponent(ICurrentAdmin admin, IMenuService menu)
    {
        _admin = admin;
        _menu = menu;
    }

    public async Task<IViewComponentResult> InvokeAsync()
    {
        var user = await _admin.GetAsync(HttpContext.RequestAborted);
        var items = user is null
            ? Array.Empty<MenuNode>()
            : await _menu.GetVisibleTreeAsync(user, HttpContext.RequestAborted);
        return View(new MenuViewModel(items, PathNormalizer.Normalize(HttpContext.Request.Path)));
    }
}

/// <summary>Model of the menu view: visible items plus active-item detection.</summary>
public sealed class MenuViewModel
{
    private readonly int? _activeId;
    private readonly HashSet<int> _expanded = new();

    public MenuViewModel(IReadOnlyList<MenuNode> items, string currentPath)
    {
        Items = items;

        // Longest matching internal URL wins (so "/admin/posts" beats "/admin").
        var best = MenuNode.Flatten(items)
            .Where(x => !x.Node.IsGroup && !x.Node.IsExternal)
            .Select(x => (x.Node, Url: PathNormalizer.Normalize(x.Node.Url)))
            .Where(x => currentPath.Equals(x.Url, StringComparison.OrdinalIgnoreCase)
                        || (x.Url != "/" && currentPath.StartsWith(x.Url + "/", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => x.Url.Length)
            .Select(x => (MenuNode?)x.Node)
            .FirstOrDefault();

        _activeId = best?.Id;
        if (best is not null)
        {
            MarkAncestors(items, best.Id);
        }
    }

    public IReadOnlyList<MenuNode> Items { get; }

    public bool IsActive(MenuNode node) => node.Id == _activeId;

    public bool IsExpanded(MenuNode node) => _expanded.Contains(node.Id);

    private bool MarkAncestors(IEnumerable<MenuNode> nodes, int id)
    {
        foreach (var node in nodes)
        {
            if (node.Id == id || MarkAncestors(node.Children, id))
            {
                if (node.Children.Count > 0)
                {
                    _expanded.Add(node.Id);
                }

                return true;
            }
        }

        return false;
    }
}
