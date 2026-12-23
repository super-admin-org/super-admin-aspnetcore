using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace SuperAdmin.Panel.Internal;

/// <summary>
/// The menu of a TreeParent item: the rows of the same tree, indented by their depth. A row can't move below itself, and a
/// parent is left out when the row would end up deeper than <c>MaxDepth</c>.
/// </summary>
internal sealed class TreeParentPart<T> : IRelatedPart<T>
    where T : class
{
    private readonly IProperty _parent;

    public TreeParentPart(IProperty parent) => _parent = parent;

    /// <summary>The tree of the resource. The resource sets it once its <c>Tree</c> is complete.</summary>
    public Tree<T>? Tree { get; set; }

    public string Name => _parent.Name;

    public bool IsRequired => false;

    private Tree<T> Bound => Tree ?? throw new InvalidOperationException("TreeParent needs a resource that shows a tree.");

    public Task<IReadOnlyList<PanelOption>> OptionsAsync(FormRequest request) => request.OptionsAsync(this, async () =>
    {
        var tree = Bound;
        var (top, measure) = await LoadAsync(request);
        var self = request.IsNew || request.Row is not T row ? null : TreeRows<T>.KeyOf(tree, row);
        var height = self is not null && measure.Height.TryGetValue(self, out var below) ? below : 0;
        var options = new List<PanelOption>();
        void Walk(TreeNode<T> node)
        {
            if (node.Key == self)
            {
                return;
            }

            var depth = measure.Depth[node.Key];
            if (tree.Depth is not { } most || depth + 1 + height <= most)
            {
                options.Add(new PanelOption(node.Key, new string('\u00A0', (depth - 1) * 4) + (tree.TitleOf(node.Row) ?? node.Key)));
            }

            foreach (var child in node.Children)
            {
                Walk(child);
            }
        }

        foreach (var node in top)
        {
            Walk(node);
        }

        return (IReadOnlyList<PanelOption>)options;
    });

    public IReadOnlyList<string> Chosen(T row) => Bound.ParentProperty.PropertyInfo!.GetValue(row) is { } value && !Equals(value, Bound.Top)
        ? new[] { ValueText.Write(value) }
        : Array.Empty<string>();

    public async Task<bool> SetAsync(T row, IReadOnlyList<string> keys, FormRequest request)
    {
        var tree = Bound;
        var property = tree.ParentProperty.PropertyInfo!;
        var before = property.GetValue(row);
        object? value;
        if (keys.Count == 0 || keys[0].Length == 0)
        {
            value = tree.Top;
        }
        else if ((await OptionsAsync(request)).Any(o => ValueText.Write(o.Value) == keys[0]) && ValueText.TryParse(tree.KeyProperty.ClrType, keys[0], out var parsed, out _))
        {
            value = parsed;
        }
        else
        {
            return false;
        }

        property.SetValue(row, value);

        // A row that is new or has a new parent goes to the end of its siblings.
        if (request.IsNew || !Equals(before, value))
        {
            var (_, _, rows) = await RowsAsync(request);
            var order = tree.OrderProperty.PropertyInfo!;
            var parent = value is null || Equals(value, tree.Top) ? null : ValueText.Write(value);
            var self = request.IsNew ? null : TreeRows<T>.KeyOf(tree, row);
            var last = rows.Where(r => TreeRows<T>.ParentOf(tree, r) == parent && TreeRows<T>.KeyOf(tree, r) != self)
                .Select(r => Convert.ToInt64(order.GetValue(r), System.Globalization.CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max();
            try
            {
                order.SetValue(row, Convert.ChangeType(last + 1, tree.OrderProperty.ClrType, System.Globalization.CultureInfo.InvariantCulture));
            }
            catch (OverflowException)
            {
                return false;
            }
        }

        return true;
    }

    private async Task<(List<TreeNode<T>> Top, (Dictionary<string, int> Depth, Dictionary<string, int> Height) Measure)> LoadAsync(FormRequest request)
    {
        var (top, measure, _) = await RowsAsync(request);
        return (top, measure);
    }

    /// <summary>The rows of the tree, read once for the request.</summary>
    private async Task<(List<TreeNode<T>> Top, (Dictionary<string, int> Depth, Dictionary<string, int> Height) Measure, List<T> Rows)> RowsAsync(FormRequest request)
    {
        var items = request.Context.Http.Items;
        if (items.TryGetValue(this, out var loaded) && loaded is ValueTuple<List<TreeNode<T>>, (Dictionary<string, int>, Dictionary<string, int>), List<T>> found)
        {
            return found;
        }

        var tree = Bound;
        var rows = await TreeRows<T>.Base(tree, request.Database, request.Context).AsNoTracking().Take(TreeRows<T>.Most).ToListAsync(request.Context.Cancelled);
        var top = TreeRows<T>.Build(tree, rows);
        var result = (top, TreeRows<T>.Measure(top), rows);
        items[this] = result;
        return result;
    }
}
