using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace SuperAdmin.Panel.Internal;

/// <summary>What all resources of the panel know of each other: the resource of each entity, for the links between their pages.</summary>
internal sealed class PanelSite
{
    public Dictionary<Type, ResourceInfo> ByEntity { get; } = new();

    /// <summary>The entity of a resource class: the first type argument of its <c>Resource&lt;TEntity, TContext&gt;</c>.</summary>
    public static Type? EntityOf(Type type)
    {
        for (var at = type; at is not null; at = at.BaseType)
        {
            if (at.IsGenericType && at.GetGenericTypeDefinition() == typeof(Resource<,>))
            {
                return at.GetGenericArguments()[0];
            }
        }

        return null;
    }

    /// <summary>The path of a row's detail page, such as <c>/admin/posts/3</c>.</summary>
    public static string ShowPath(ResourceInfo info, string key) => info.Path + "/" + Uri.EscapeDataString(key);
}

/// <summary>One request of a detail page.</summary>
internal sealed class ShowRequest(PanelContext context, DbContext database, string filesUrl, PanelSite site)
{
    public PanelContext Context { get; } = context;

    public DbContext Database { get; } = database;

    public string FilesUrl { get; } = filesUrl;

    public PanelSite Site { get; } = site;

    public string PathBase => Context.Http.Request.PathBase.Value ?? "";

    /// <summary>The link to the detail page of a row of another entity, when it has a resource and the admin may open it.</summary>
    public async Task<string?> LinkAsync<TRow>(TRow row, RowKeys<TRow> keys)
        where TRow : class =>
        keys.Exist && Site.ByEntity.TryGetValue(typeof(TRow), out var info)
            ? await PanelGuard.UrlIfAllowedAsync(Context, PanelSite.ShowPath(info, keys.Of(row)))
            : null;

    /// <summary>This page's URL with some values of its query replaced, so each table keeps its own page and order.</summary>
    public string Url(params (string Key, string? Value)[] values)
    {
        var request = Context.Http.Request;
        var pairs = request.Query.Where(q => values.All(v => v.Key != q.Key))
            .SelectMany(q => q.Value.Select(v => (q.Key, Value: v ?? "")))
            .Concat(values.Where(v => !string.IsNullOrEmpty(v.Value)).Select(v => (v.Key, Value: v.Value!)))
            .Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value));
        var query = string.Join("&", pairs);
        return PathBase + request.Path + (query.Length > 0 ? "?" + query : "");
    }

    public string Query(string key) => Context.Http.Request.Query[key] is { Count: > 0 } value ? value.ToString() : "";
}

/// <summary>A panel of a detail page below its fields.</summary>
internal interface IShowPart<T>
    where T : class
{
    Task<string> HtmlAsync(T row, ShowRequest request);
}

/// <summary>Renders the fields of a detail page, or of a panel of one related row.</summary>
internal static class ShowFields
{
    public static async Task<string> HtmlAsync<T>(Show<T> show, T row, ShowRequest request)
        where T : class
    {
        var options = await GridList<T>.OptionsAsync(show.Fields, request.Context);
        var cells = new CellRenderer<T>(request.PathBase, request.FilesUrl, canEdit: false, options);
        var html = new StringBuilder("<dl class=\"row mb-0 sa-show-fields\">");
        foreach (var item in show.Items)
        {
            if (item is null)
            {
                html.Append("<div class=\"col-12\"><hr class=\"my-2\" /></div>");
                continue;
            }

            if (item is not GridColumn<T> column)
            {
                continue;
            }

            var value = cells.Html(column, row);
            html.Append("<dt class=\"col-sm-4 col-lg-3\">").Append(ValueText.Encode(column.Title));
            if (column.HelpText is { } help)
            {
                html.Append(" <i class=\"icon-question-circle text-body-secondary\" title=\"").Append(ValueText.Encode(help)).Append("\"></i>");
            }

            html.Append("</dt><dd class=\"col-sm-8 col-lg-9 sa-show-value\">")
                .Append(value.Length == 0 ? "<span class=\"text-body-secondary\">—</span>" : value).Append("</dd>");
        }

        return html.Append("</dl>").ToString();
    }
}

/// <summary>A panel with the one row of a relationship.</summary>
internal sealed class OneShowPart<T, TRelated>(string title, PropertyInfo member, IEntityType target, Show<TRelated> show) : IShowPart<T>
    where T : class
    where TRelated : class
{
    private readonly RowKeys<TRelated> _keys = new(target);

    public async Task<string> HtmlAsync(T row, ShowRequest request)
    {
        var related = member.GetValue(row) as TRelated;
        var html = new StringBuilder("<div class=\"card mb-3 sa-show-one\" data-manual=\"show-one\"><div class=\"card-header d-flex align-items-center gap-2\"><span class=\"fw-semibold\">")
            .Append(ValueText.Encode(title)).Append("</span>");
        if (related is not null && await request.LinkAsync(related, _keys) is { } link)
        {
            html.Append("<a class=\"btn btn-sm btn-outline-secondary ms-auto\" href=\"").Append(ValueText.Encode(link)).Append("\"><i class=\"icon-eye\"></i> View</a>");
        }

        html.Append("</div><div class=\"card-body\">")
            .Append(related is null ? "<p class=\"text-body-secondary m-0\">None.</p>" : await ShowFields.HtmlAsync(show, related, request));
        return html.Append("</div></div>").ToString();
    }
}

/// <summary>A table of the rows of a relationship, with its own pages and order in the query: <c>comments.page</c>, <c>comments.sort</c>.</summary>
internal sealed class ManyShowPart<T, TChild>(string title, string key, Expression<Func<T, IEnumerable<TChild>>> relationship, RowKeys<T> parentKeys, IEntityType target, Grid<TChild> grid)
    : IShowPart<T>
    where T : class
    where TChild : class
{
    private readonly RowKeys<TChild> _keys = new(target);

    public async Task<string> HtmlAsync(T row, ShowRequest request)
    {
        var context = request.Context;
        var match = parentKeys.Match(new[] { parentKeys.Of(row) })!;
        var rows = request.Database.Set<T>().AsNoTracking().Where(match).SelectMany(relationship);
        rows = grid.Queries.Aggregate(rows, (query, change) => change(query, context));
        var total = await rows.CountAsync(context.Cancelled);
        var size = grid.HasPages ? grid.RowsPerPage : RowKeys<TChild>.Most;
        var pages = Math.Max(1, (total + size - 1) / size);
        var page = Math.Clamp(int.TryParse(request.Query(key + ".page"), out var number) ? number : 1, 1, pages);
        var sort = request.Query(key + ".sort");
        var columns = grid.Columns.Where(c => !c.IsHidden).ToList();
        var sorted = columns.FirstOrDefault(c => c.SortExpression is not null && c.Key == sort.TrimStart('-'));
        var descending = sort.StartsWith('-');
        var asDouble = Conditions.SortsDecimalsAsDouble(request.Database);
        IOrderedQueryable<TChild> ordered;
        if (sorted is not null)
        {
            ordered = _keys.ThenBy(Conditions.Order(null, rows, sorted.SortExpression!, descending, asDouble), rows, descending);
        }
        else
        {
            IOrderedQueryable<TChild>? by = null;
            foreach (var (expression, isDescending) in grid.Orders)
            {
                by = Conditions.Order(by, rows, expression, isDescending, asDouble);
            }

            ordered = _keys.ThenBy(by, rows, grid.Orders.Count > 0 && grid.Orders[^1].Descending);
        }

        var list = await GridList<TChild>.WithRelationships(grid, ordered).Skip((page - 1) * size).Take(size).ToListAsync(context.Cancelled);
        var cells = new CellRenderer<TChild>(request.PathBase, request.FilesUrl, canEdit: false, await GridList<TChild>.OptionsAsync(grid, context));
        var links = new List<string?>(list.Count);
        foreach (var child in list)
        {
            links.Add(await request.LinkAsync(child, _keys));
        }

        var hasLinks = links.Any(l => l is not null);
        var html = new StringBuilder("<div class=\"card mb-3 sa-show-many\" data-manual=\"show-many\" id=\"").Append(ValueText.Encode("show-" + key)).Append("\"><div class=\"card-header d-flex align-items-center gap-2\"><span class=\"fw-semibold\">")
            .Append(ValueText.Encode(title)).Append("</span><span class=\"badge text-bg-secondary\">").Append(total.ToString(CultureInfo.InvariantCulture)).Append("</span></div>");
        if (total == 0)
        {
            return html.Append("<div class=\"card-body\"><p class=\"text-body-secondary m-0\">None.</p></div></div>").ToString();
        }

        html.Append("<div class=\"table-responsive\"><table class=\"table table-hover align-middle mb-0 sa-grid-table\"><thead><tr>");
        foreach (var column in columns)
        {
            html.Append("<th scope=\"col\"").Append(column.IsNumber ? " class=\"text-end\"" : "").Append('>');
            if (column.SortExpression is null)
            {
                html.Append(ValueText.Encode(column.Title));
            }
            else
            {
                var isSorted = column == sorted;
                var next = !isSorted ? column.Key : descending ? "" : "-" + column.Key;
                var icon = !isSorted ? "icon-sort" : descending ? "icon-sort-down" : "icon-sort-up";
                html.Append("<a class=\"sa-grid-sort\" href=\"").Append(ValueText.Encode(request.Url((key + ".sort", next), (key + ".page", null)) + "#show-" + key)).Append("\">")
                    .Append(ValueText.Encode(column.Title)).Append(" <i class=\"").Append(icon).Append("\"></i></a>");
            }

            html.Append("</th>");
        }

        html.Append(hasLinks ? "<th class=\"sa-grid-narrow\"><span class=\"visually-hidden\">Buttons</span></th>" : "").Append("</tr></thead><tbody>");
        for (var i = 0; i < list.Count; i++)
        {
            html.Append("<tr>");
            foreach (var column in columns)
            {
                html.Append("<td").Append(column.IsNumber ? " class=\"text-end\"" : "").Append('>').Append(cells.Html(column, list[i])).Append("</td>");
            }

            if (hasLinks)
            {
                html.Append("<td class=\"sa-grid-narrow\">");
                if (links[i] is { } link)
                {
                    html.Append("<a class=\"btn btn-sm btn-outline-secondary\" href=\"").Append(ValueText.Encode(link)).Append("\" title=\"View\" aria-label=\"View\"><i class=\"icon-eye\"></i></a>");
                }

                html.Append("</td>");
            }

            html.Append("</tr>");
        }

        html.Append("</tbody></table></div>");
        if (pages > 1)
        {
            html.Append("<div class=\"card-footer d-flex align-items-center gap-2 small\"><span class=\"text-body-secondary\">Page ")
                .Append(page.ToString(CultureInfo.InvariantCulture)).Append(" of ").Append(pages.ToString(CultureInfo.InvariantCulture)).Append("</span>")
                .Append("<nav class=\"ms-auto\" aria-label=\"Pages of ").Append(ValueText.Encode(title)).Append("\"><ul class=\"pagination pagination-sm m-0\">");
            Pager(html, request, page - 1, page > 1, "Previous", "icon-angle-left");
            Pager(html, request, page + 1, page < pages, "Next", "icon-angle-right");
            html.Append("</ul></nav></div>");
        }

        return html.Append("</div>").ToString();
    }

    private void Pager(StringBuilder html, ShowRequest request, int page, bool isOpen, string label, string icon)
    {
        html.Append("<li class=\"page-item").Append(isOpen ? "" : " disabled").Append("\"><a class=\"page-link\" href=\"")
            .Append(isOpen ? ValueText.Encode(request.Url((key + ".page", page.ToString(CultureInfo.InvariantCulture))) + "#show-" + key) : "#")
            .Append("\" aria-label=\"").Append(label).Append("\"><i class=\"").Append(icon).Append("\"></i></a></li>");
    }
}

/// <summary>A widget of the application below the fields.</summary>
internal sealed class ContentShowPart<T>(Func<T, PanelContext, Task<PanelWidget?>> content) : IShowPart<T>
    where T : class
{
    public async Task<string> HtmlAsync(T row, ShowRequest request) => await PanelWidget.HtmlAsync(await content(row, request.Context), request.Context);
}
