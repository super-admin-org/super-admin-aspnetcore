using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SuperAdmin.Rbac;

namespace SuperAdmin.Panel.Internal;

/// <summary>One row of a tree with the rows below it.</summary>
internal sealed record TreeNode<T>(T Row, string Key, List<TreeNode<T>> Children);

/// <summary>Reads the rows of a tree and puts them together.</summary>
internal static class TreeRows<T>
    where T : class
{
    /// <summary>A tree page shows at most this many rows.</summary>
    public const int Most = 5000;

    public static IQueryable<T> Base(Tree<T> tree, DbContext database, PanelContext context) =>
        tree.Queries.Aggregate(database.Set<T>().AsQueryable(), (rows, query) => query(rows, context));

    public static string KeyOf(Tree<T> tree, T row) => ValueText.Write(tree.KeyProperty.PropertyInfo!.GetValue(row));

    public static string? ParentOf(Tree<T> tree, T row) =>
        tree.ParentProperty.PropertyInfo!.GetValue(row) is { } parent && !Equals(parent, tree.Top) ? ValueText.Write(parent) : null;

    /// <summary>The top rows, each with the rows below it, in their order. A row whose parent the query leaves out is at the top.</summary>
    public static List<TreeNode<T>> Build(Tree<T> tree, IEnumerable<T> rows)
    {
        var order = tree.OrderProperty.PropertyInfo!;
        var nodes = rows.Select(r => new TreeNode<T>(r, KeyOf(tree, r), new List<TreeNode<T>>()))
            .OrderBy(n => Convert.ToInt64(order.GetValue(n.Row), CultureInfo.InvariantCulture)).ToList();
        var byKey = nodes.GroupBy(n => n.Key).ToDictionary(g => g.Key, g => g.First());
        var top = new List<TreeNode<T>>();
        foreach (var node in nodes)
        {
            var parent = ParentOf(tree, node.Row);
            if (parent is not null && parent != node.Key && byKey.TryGetValue(parent, out var above) && !IsBelow(above, node, byKey, tree))
            {
                above.Children.Add(node);
            }
            else
            {
                top.Add(node);
            }
        }

        return top;
    }

    /// <summary>The rows below these rows, the deepest first.</summary>
    public static List<T> Below(Tree<T> tree, IReadOnlyCollection<T> rows, IEnumerable<T> all)
    {
        var children = all.GroupBy(r => ParentOf(tree, r) ?? "").ToDictionary(g => g.Key, g => g.ToList());
        var seen = rows.Select(r => KeyOf(tree, r)).ToHashSet();
        var found = new List<(T Row, int Depth)>();
        var next = rows.Select(r => (Row: r, Depth: 0)).ToList();
        while (next.Count > 0)
        {
            var now = next;
            next = new List<(T, int)>();
            foreach (var (row, depth) in now)
            {
                if (!children.TryGetValue(KeyOf(tree, row), out var below))
                {
                    continue;
                }

                foreach (var child in below.Where(c => seen.Add(KeyOf(tree, c))))
                {
                    found.Add((child, depth + 1));
                    next.Add((child, depth + 1));
                }
            }
        }

        return found.OrderByDescending(f => f.Depth).Select(f => f.Row).ToList();
    }

    /// <summary>The depth of each row, from 1 at the top, and the height of the rows below each one, from 0 for a row without any.</summary>
    public static (Dictionary<string, int> Depth, Dictionary<string, int> Height) Measure(List<TreeNode<T>> top)
    {
        var depth = new Dictionary<string, int>();
        var height = new Dictionary<string, int>();
        int Walk(TreeNode<T> node, int level)
        {
            depth[node.Key] = level;
            var most = 0;
            foreach (var child in node.Children)
            {
                most = Math.Max(most, Walk(child, level + 1) + 1);
            }

            height[node.Key] = most;
            return most;
        }

        foreach (var node in top)
        {
            Walk(node, 1);
        }

        return (depth, height);
    }

    // A parent that is below the row itself would make a circle: such a row goes to the top.
    private static bool IsBelow(TreeNode<T> above, TreeNode<T> node, Dictionary<string, TreeNode<T>> byKey, Tree<T> tree)
    {
        var seen = new HashSet<string>();
        for (var at = above; at is not null && seen.Add(at.Key);)
        {
            if (at.Key == node.Key)
            {
                return true;
            }

            at = ParentOf(tree, at.Row) is { } up && byKey.TryGetValue(up, out var parent) ? parent : null;
        }

        return false;
    }
}

/// <summary>The tree that replaces the list: <c>GET /admin/categories</c>, and <c>POST /admin/categories/tree</c> to save its order.</summary>
internal sealed class TreeEndpoints<T, TContext>
    where T : class
    where TContext : DbContext
{
    private readonly ResourceInfo _info;
    private readonly Grid<T> _grid;
    private readonly Tree<T> _tree;
    private readonly bool _hasShow;
    private readonly bool _canEdit;

    public TreeEndpoints(ResourceInfo info, Grid<T> grid, Tree<T> tree, bool hasShow, bool canEdit)
    {
        _info = info;
        _grid = grid;
        _tree = tree;
        _hasShow = hasShow;
        _canEdit = canEdit;
    }

    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(_info.Path, PanelGuard.Guarded(ShowAsync)).WithDisplayName(_info.Title)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor { DisplayName = _info.Title });
        if (_tree.CanSave)
        {
            endpoints.MapPost(_info.Path + "/tree", PanelGuard.Guarded(SaveAsync, _info.KeepsHistory)).WithDisplayName("Order " + _info.Title);
        }
    }

    private async Task ShowAsync(PanelContext context)
    {
        var http = context.Http;
        var pathBase = http.Request.PathBase.Value ?? "";
        var database = context.Get<TContext>();
        var rows = _tree.Includes.Aggregate(TreeRows<T>.Base(_tree, database, context).AsNoTracking(), (query, path) => query.Include(path));
        var list = await (_tree.Includes.Count > 1 ? rows.AsSplitQuery() : rows).Take(TreeRows<T>.Most + 1).ToListAsync(context.Cancelled);
        var isCut = list.Count > TreeRows<T>.Most;
        var top = TreeRows<T>.Build(_tree, list.Take(TreeRows<T>.Most));
        var canSave = _tree.CanSave && !isCut && await PanelGuard.UrlIfAllowedAsync(context, _info.Path + "/tree", "POST") is not null;
        var canDelete = _grid.CanDelete && await PanelGuard.UrlIfAllowedAsync(context, _info.Path + "/delete", "POST") is not null;
        var tokens = context.Get<IAntiforgery>().GetAndStoreTokens(http);
        var isText = !ValueText.IsNumber(Nullable.GetUnderlyingType(_tree.KeyProperty.ClrType) ?? _tree.KeyProperty.ClrType);

        var html = new StringBuilder();
        if (isCut)
        {
            html.Append("<div class=\"alert alert-warning\">The tree shows the first ").Append(TreeRows<T>.Most.ToString(CultureInfo.InvariantCulture))
                .Append(" rows only, so it can't be ordered here. Narrow it with Query.</div>");
        }

        html.Append("<div class=\"card card-body sa-tree-page\" data-sa-tree").Append(isText ? " data-sa-tree-text" : "").Append(canSave ? "" : " data-sa-tree-fixed")
            .Append(" data-sa-grid data-url=\"").Append(E(pathBase + _info.Path)).Append("\" data-token-name=\"").Append(E(tokens.FormFieldName))
            .Append("\" data-token=\"").Append(E(tokens.RequestToken)).Append("\">")
            .Append("<div class=\"d-flex flex-wrap align-items-center gap-2 mb-3\" data-manual=\"tree-tools\">")
            .Append("<button type=\"button\" class=\"btn btn-sm btn-outline-secondary\" data-sa-tree-toggle=\"open\" hidden><i class=\"icon-plus-square\"></i> Expand</button>")
            .Append("<button type=\"button\" class=\"btn btn-sm btn-outline-secondary\" data-sa-tree-toggle=\"close\" hidden><i class=\"icon-minus-square\"></i> Collapse</button>");
        if (canSave)
        {
            html.Append("<form method=\"post\" action=\"").Append(E(pathBase + _info.Path + "/tree")).Append("\" class=\"d-flex flex-wrap align-items-center gap-2 m-0\" data-sa-tree-form>")
                .Append("<input type=\"hidden\" name=\"").Append(E(tokens.FormFieldName)).Append("\" value=\"").Append(E(tokens.RequestToken)).Append("\" />")
                .Append("<input type=\"hidden\" name=\"order\" data-sa-tree-order />")
                .Append("<button type=\"submit\" class=\"btn btn-sm btn-primary\" data-sa-tree-save hidden disabled data-manual=\"tree-save\"><i class=\"icon-save\"></i> Save order</button>")
                .Append("<span class=\"small text-muted\" role=\"status\" data-sa-tree-status></span></form>");
        }

        if (_tree.CanRefresh)
        {
            html.Append("<a class=\"btn btn-sm btn-outline-secondary ms-auto\" href=\"").Append(E(pathBase + _info.Path)).Append("\"><i class=\"icon-sync\"></i> Refresh</a>");
        }

        html.Append("</div><ol class=\"sa-tree-list\" data-sa-tree-root data-manual=\"tree\">");
        foreach (var node in top)
        {
            await NodeAsync(html, node, context, canDelete);
        }

        html.Append("</ol>");
        if (top.Count == 0)
        {
            html.Append("<p class=\"text-muted m-0\">There are no rows yet.</p>");
        }

        html.Append("</div>");

        var actions = _tree.CanCreate && _grid.NewUrl is { } create && await PanelGuard.UrlIfAllowedAsync(context, create.StartsWith("~/", StringComparison.Ordinal) ? create[1..] : create) is { } link
            ? "<a class=\"btn btn-success\" href=\"" + E(link) + "\" data-manual=\"new\"><i class=\"icon-plus\"></i> New</a>"
            : null;
        await ViewText.ShowAsync(http, PageView.View, new PageView { Title = _info.Title, Actions = actions, Html = html.ToString() });
    }

    private async Task NodeAsync(StringBuilder html, TreeNode<T> node, PanelContext context, bool canDelete)
    {
        var title = _tree.TitleOf(node.Row) ?? node.Key;
        var main = _tree.BranchContent is { } branch
            ? branch(node.Row) is PanelWidget widget ? await PanelWidget.HtmlAsync(widget, context) : ValueText.Html(branch(node.Row))
            : "<strong>" + E(title) + "</strong>";
        html.Append("<li data-sa-tree-item=\"").Append(E(node.Key)).Append("\"><div class=\"sa-tree-row\" data-sa-row data-id=\"").Append(E(_grid.Keys.Of(node.Row))).Append("\">")
            .Append("<button type=\"button\" class=\"sa-tree-handle\" data-sa-tree-handle hidden aria-label=\"Move ").Append(E(title))
            .Append(": drag, or use the arrow keys\" title=\"Drag to move (or use the arrow keys)\"><i class=\"icon-grip-vertical\" aria-hidden=\"true\"></i></button>")
            .Append("<button type=\"button\" class=\"sa-tree-branch\" data-sa-tree-branch hidden aria-expanded=\"true\" aria-label=\"Open or close ").Append(E(title))
            .Append("\"><i class=\"icon-angle-down\" aria-hidden=\"true\"></i></button><div class=\"sa-tree-main\">").Append(main).Append("</div><div class=\"sa-actions d-flex gap-1\">");
        var key = _grid.Keys.Of(node.Row);
        if (_hasShow && await PanelGuard.UrlIfAllowedAsync(context, PanelSite.ShowPath(_info, key)) is { } view)
        {
            html.Append("<a class=\"btn btn-sm btn-outline-secondary\" href=\"").Append(E(view)).Append("\" title=\"View\" aria-label=\"View\"><i class=\"icon-eye\"></i></a>");
        }

        if (_canEdit && await PanelGuard.UrlIfAllowedAsync(context, FormEndpoints<T, TContext>.EditPath(_info, key)) is { } edit)
        {
            html.Append("<a class=\"btn btn-sm btn-outline-primary\" href=\"").Append(E(edit)).Append("\" title=\"Edit\" aria-label=\"Edit\"><i class=\"icon-edit\"></i></a>");
        }

        if (canDelete)
        {
            html.Append("<button type=\"button\" class=\"btn btn-sm btn-outline-danger\" data-sa-delete data-sa-question=\"")
                .Append(E(node.Children.Count > 0 ? $"Delete \"{title}\" and the rows below it?" : $"Delete \"{title}\"?"))
                .Append("\" title=\"Delete\" aria-label=\"Delete\"><i class=\"icon-trash\"></i></button>");
        }

        html.Append("</div></div><ol class=\"sa-tree-list\">");
        foreach (var child in node.Children)
        {
            await NodeAsync(html, child, context, canDelete);
        }

        html.Append("</ol></li>");
    }

    /// <summary>Saves the order: each row's parent and its number below that parent. Nothing changes when the rows changed meanwhile.</summary>
    private async Task SaveAsync(PanelContext context)
    {
        var http = context.Http;
        var form = await http.Request.ReadFormAsync(context.Cancelled);
        var flash = context.Get<ITempDataDictionaryFactory>().GetTempData(http);
        try
        {
            await OrderAsync(context, form["order"].ToString());
            flash[PanelGuard.FlashSuccess] = "The order is saved.";
        }
        catch (PanelRefusedException refused)
        {
            flash[PanelGuard.FlashError] = refused.Message;
        }

        flash.Save();
        http.Response.StatusCode = StatusCodes.Status303SeeOther;
        http.Response.Headers.Location = (http.Request.PathBase.Value ?? "") + _info.Path;
    }

    private async Task OrderAsync(PanelContext context, string json)
    {
        var placed = new List<(string Key, string? Parent, int Number, int Depth)>();
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 256 });
            Read(document.RootElement, null, 1);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        {
            throw new PanelRefusedException("The order could not be read. Load the page again.");
        }

        if (_tree.Depth is { } most && placed.Any(p => p.Depth > most))
        {
            throw new PanelRefusedException($"The tree can be {most.ToString(CultureInfo.InvariantCulture)} levels deep at most, so the order is not saved.");
        }

        var database = context.Get<TContext>();
        var rows = await TreeRows<T>.Base(_tree, database, context).AsTracking().ToListAsync(context.Cancelled);
        var byKey = rows.ToDictionary(r => TreeRows<T>.KeyOf(_tree, r));
        if (placed.Count != byKey.Count || placed.Select(p => p.Key).Distinct().Count() != placed.Count || placed.Any(p => !byKey.ContainsKey(p.Key)))
        {
            throw new PanelRefusedException("Someone added or deleted a row meanwhile, so the order is not saved. Load the page again.");
        }

        var key = _tree.KeyProperty.PropertyInfo!;
        foreach (var (rowKey, parent, number, _) in placed)
        {
            var row = byKey[rowKey];
            var entry = database.Entry(row);
            var parentValue = parent is null ? _tree.Top : key.GetValue(byKey[parent]);
            if (parent is null && TreeRows<T>.ParentOf(_tree, row) is { } above && !byKey.ContainsKey(above))
            {
                // Its parent is a row that this admin does not see. The page shows it at the top, but it stays where it is.
                parentValue = entry.Property(_tree.ParentProperty.Name).CurrentValue;
            }

            if (!Equals(entry.Property(_tree.ParentProperty.Name).CurrentValue, parentValue))
            {
                entry.Property(_tree.ParentProperty.Name).CurrentValue = parentValue;
            }

            object order;
            try
            {
                order = Convert.ChangeType(number, _tree.OrderProperty.ClrType, CultureInfo.InvariantCulture);
            }
            catch (OverflowException)
            {
                throw new PanelRefusedException("There are too many rows for the numbers of their order.");
            }

            if (!Equals(entry.Property(_tree.OrderProperty.Name).CurrentValue, order))
            {
                entry.Property(_tree.OrderProperty.Name).CurrentValue = order;
            }
        }

        try
        {
            await database.SaveChangesAsync(context.Cancelled);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new PanelRefusedException("Someone else changed a row meanwhile, so the order is not saved. Load the page again.");
        }
        catch (DbUpdateException error)
        {
            context.Get<ILoggerFactory>().CreateLogger("SuperAdmin.Panel").LogWarning(error, "The order of {Resource} could not be saved.", _info.Slug);
            throw new PanelRefusedException("The database did not save the order.");
        }

        void Read(JsonElement list, string? parent, int depth)
        {
            if (list.ValueKind != JsonValueKind.Array)
            {
                throw new FormatException();
            }

            var number = 0;
            foreach (var item in list.EnumerateArray())
            {
                var id = item.GetProperty("id");
                var rowKey = id.ValueKind == JsonValueKind.Number ? id.GetRawText() : id.GetString() ?? throw new FormatException();
                placed.Add((rowKey, parent, ++number, depth));
                if (item.TryGetProperty("children", out var children))
                {
                    Read(children, rowKey, depth + 1);
                }
            }
        }
    }

    private static string E(string? text) => ValueText.Encode(text);
}
