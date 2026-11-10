using System.Collections.Frozen;

namespace SuperAdmin.Rbac.Menu;

/// <summary>One sidebar menu item with its children.</summary>
public sealed record MenuNode
{
    public required int Id { get; init; }
    public int? ParentId { get; init; }
    public int SortOrder { get; init; }
    public required string Title { get; init; }
    public required string Icon { get; init; }
    public string? Url { get; init; }
    public string Target { get; init; } = "_self";
    public int? PermissionId { get; init; }
    public bool CheckUrlAccess { get; init; } = true;
    public bool IsActive { get; init; } = true;
    public FrozenSet<int> RoleIds { get; init; } = FrozenSet<int>.Empty;
    public IReadOnlyList<MenuNode> Children { get; init; } = Array.Empty<MenuNode>();

    /// <summary>Item without a URL: only a header for its children.</summary>
    public bool IsGroup => string.IsNullOrWhiteSpace(Url);

    public bool IsExternal => IsExternalUrl(Url);

    public static bool IsExternalUrl(string? url) =>
        url is not null
        && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    /// <summary>Builds a tree from a flat, already sorted list. Orphans become roots; cycles are cut.</summary>
    public static IReadOnlyList<MenuNode> BuildTree(IReadOnlyList<MenuNode> flat)
    {
        var ids = flat.Select(n => n.Id).ToHashSet();
        var byParent = flat
            .GroupBy(n => n.ParentId is int p && ids.Contains(p) ? p : 0)
            .ToDictionary(g => g.Key, g => g.ToList());

        var visited = new HashSet<int>();

        IReadOnlyList<MenuNode> Build(int parentId)
        {
            if (!byParent.TryGetValue(parentId, out var children))
            {
                return Array.Empty<MenuNode>();
            }

            var list = new List<MenuNode>(children.Count);
            foreach (var child in children)
            {
                if (!visited.Add(child.Id))
                {
                    continue;
                }

                list.Add(child with { Children = Build(child.Id) });
            }

            return list;
        }

        return Build(0);
    }

    public static IEnumerable<(MenuNode Node, int Depth)> Flatten(IEnumerable<MenuNode> nodes, int depth = 0)
    {
        foreach (var node in nodes)
        {
            yield return (node, depth);
            foreach (var child in Flatten(node.Children, depth + 1))
            {
                yield return child;
            }
        }
    }
}

internal sealed record MenuTree(string Version, IReadOnlyList<MenuNode> Roots);
