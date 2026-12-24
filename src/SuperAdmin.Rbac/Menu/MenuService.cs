using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Caching;

namespace SuperAdmin.Rbac.Menu;

/// <summary>Reads the sidebar menu and filters it for a user.</summary>
public interface IMenuService
{
    /// <summary>The whole menu tree, including inactive items.</summary>
    Task<IReadOnlyList<MenuNode>> GetFullTreeAsync(CancellationToken ct = default);

    /// <summary>Only the items this user may see. Group headers without visible children are removed.</summary>
    Task<IReadOnlyList<MenuNode>> GetVisibleTreeAsync(AccessSnapshot user, CancellationToken ct = default);
}

internal sealed class MenuService : IMenuService
{
    private readonly RbacCache _cache;

    public MenuService(RbacCache cache) => _cache = cache;

    public async Task<IReadOnlyList<MenuNode>> GetFullTreeAsync(CancellationToken ct = default) =>
        (await _cache.GetMenuAsync(ct)).Roots;

    public async Task<IReadOnlyList<MenuNode>> GetVisibleTreeAsync(AccessSnapshot user, CancellationToken ct = default)
    {
        var tree = await _cache.GetMenuAsync(ct);
        var rules = await _cache.GetRulesAsync(ct);
        return Filter(tree.Roots, user, rules);
    }

    /// <summary>
    /// Visible when: active, AND (no roles or user has one), AND (no permission or user holds it),
    /// AND (URL check off, external/empty URL, or the user may GET the URL).
    /// Super admins see every active item.
    /// </summary>
    internal static IReadOnlyList<MenuNode> Filter(IEnumerable<MenuNode> nodes, AccessSnapshot user, CompiledRuleSet rules)
    {
        var result = new List<MenuNode>();
        foreach (var node in nodes)
        {
            if (!node.IsActive || !user.IsActive)
            {
                continue;
            }

            if (!user.IsSuperAdmin)
            {
                if (node.RoleIds.Count > 0 && !node.RoleIds.Overlaps(user.RoleIds) && !node.RoleIds.Overlaps(user.InheritedRoleIds))
                {
                    continue;
                }

                if (node.PermissionId is int permissionId && !user.HasWildcard && !user.PermissionIds.Contains(permissionId))
                {
                    continue;
                }

                if (node.CheckUrlAccess && !node.IsGroup && !node.IsExternal
                    && !AccessEvaluator.CanAccessUrl(user, rules, "GET", node.Url!))
                {
                    continue;
                }
            }

            var children = Filter(node.Children, user, rules);
            if (node.IsGroup && children.Count == 0)
            {
                continue;
            }

            result.Add(node with { Children = children });
        }

        return result;
    }
}
