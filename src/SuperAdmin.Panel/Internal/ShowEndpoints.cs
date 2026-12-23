using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace SuperAdmin.Panel.Internal;

/// <summary>The detail page of a row: <c>GET /admin/posts/{id}</c>.</summary>
internal sealed class ShowEndpoints<T, TContext>
    where T : class
    where TContext : DbContext
{
    private readonly ResourceInfo _info;
    private readonly Grid<T> _grid;
    private readonly Show<T> _show;
    private readonly bool _canEdit;

    /// <summary>The page of a resource. <paramref name="canEdit"/> tells that the resource has an edit page.</summary>
    public ShowEndpoints(ResourceInfo info, Grid<T> grid, Show<T> show, bool canEdit)
    {
        _info = info;
        _grid = grid;
        _show = show;
        _canEdit = canEdit;
    }

    public void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet(_info.Path + "/{id}", PanelGuard.Guarded(ShowAsync)).WithDisplayName("View " + _info.Title);

    private async Task ShowAsync(PanelContext context)
    {
        var database = context.Get<TContext>();
        var key = context.Http.GetRouteValue("id") as string ?? "";
        var match = _grid.Keys.Match(new[] { key });
        T? row = null;
        if (match is not null)
        {
            var rows = GridList<T>.WithRelationships(_show.Fields, GridList<T>.Base(_grid, database.Set<T>(), context).AsNoTracking());
            row = await rows.FirstOrDefaultAsync(match, context.Cancelled);
        }

        if (row is null)
        {
            await PanelGuard.NotFoundAsync(context, "This row does not exist, or it was deleted.");
            return;
        }

        var request = new ShowRequest(context, database, context.Get<IOptions<SuperAdminPanelOptions>>().Value.FilesUrl, _info.Site);
        var html = new StringBuilder("<div class=\"card mb-3 sa-show\" data-manual=\"show-fields\"><div class=\"card-body\">")
            .Append(await ShowFields.HtmlAsync(_show, row, request)).Append("</div></div>");
        foreach (var part in _show.Parts)
        {
            html.Append(await part.HtmlAsync(row, request));
        }

        var rowKey = _grid.Keys.Of(row);
        var actions = new StringBuilder("<div class=\"d-flex flex-wrap gap-2\" data-manual=\"show-buttons\">");
        foreach (var (label, icon, url) in _show.Tools)
        {
            if (url(row) is { Length: > 0 } link)
            {
                actions.Append("<a class=\"btn btn-sm btn-outline-secondary\" href=\"").Append(ValueText.Encode(ValueText.AppUrl(link, request.PathBase))).Append("\">")
                    .Append(icon.Length > 0 ? "<i class=\"" + ValueText.Encode(icon) + "\"></i> " : "").Append(ValueText.Encode(label)).Append("</a>");
            }
        }

        if (_show.CanEdit && _canEdit && await PanelGuard.UrlIfAllowedAsync(context, FormEndpoints<T, TContext>.EditPath(_info, rowKey)) is { } edit)
        {
            actions.Append("<a class=\"btn btn-sm btn-primary\" href=\"").Append(ValueText.Encode(edit)).Append("\"><i class=\"icon-edit\"></i> Edit</a>");
        }

        if (_show.CanDelete && _grid.CanDelete && await PanelGuard.UrlIfAllowedAsync(context, _info.Path + "/delete", "POST") is not null)
        {
            var tokens = context.Get<IAntiforgery>().GetAndStoreTokens(context.Http);
            actions.Append("<span data-sa-grid data-url=\"").Append(ValueText.Encode(request.PathBase + _info.Path)).Append("\" data-token-name=\"").Append(ValueText.Encode(tokens.FormFieldName))
                .Append("\" data-token=\"").Append(ValueText.Encode(tokens.RequestToken)).Append("\"><span data-sa-row data-id=\"").Append(ValueText.Encode(rowKey))
                .Append("\"><button type=\"button\" class=\"btn btn-sm btn-outline-danger\" data-sa-delete data-sa-next=\"").Append(ValueText.Encode(request.PathBase + _info.Path))
                .Append("\"><i class=\"icon-trash\"></i> Delete</button></span></span>");
        }

        if (_show.CanList && await PanelGuard.UrlIfAllowedAsync(context, _info.Path) is { } list)
        {
            actions.Append("<a class=\"btn btn-sm btn-outline-secondary\" href=\"").Append(ValueText.Encode(list)).Append("\"><i class=\"icon-arrow-left\"></i> Back to the list</a>");
        }

        await ViewText.ShowAsync(context.Http, PageView.View, new PageView
        {
            Title = _info.Title + " — " + (_show.Heading?.Invoke(row) is { Length: > 0 } heading ? heading : "Details"),
            Actions = actions.Append("</div>").ToString(),
            Html = html.ToString(),
        });
    }
}
