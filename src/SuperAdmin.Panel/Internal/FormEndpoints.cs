using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authorization;

namespace SuperAdmin.Panel.Internal;

/// <summary>Everything that the view of a form shows. All URLs hold the application's base path.</summary>
internal sealed class FormView
{
    public required string Title { get; init; }

    public required bool IsNew { get; init; }

    public required string ListUrl { get; init; }

    public required string ActionUrl { get; init; }

    public required string TokenName { get; init; }

    public required string Token { get; init; }

    public required string Html { get; init; }

    /// <summary>Where the page goes back to: the list, with its search and filters when the admin came from there.</summary>
    public required string BackUrl { get; init; }

    /// <summary>Why nothing was saved, for a problem that belongs to no input.</summary>
    public string? Message { get; init; }

    public int Problems { get; init; }

    public bool CanContinue { get; init; }

    public bool CanAddAnother { get; init; }

    /// <summary>The detail page of the row on its edit page, when the admin may open it.</summary>
    public string? ViewUrl { get; init; }
}

/// <summary>
/// The create and edit pages of a resource: <c>GET</c> and <c>POST /admin/posts/create</c>, and <c>/admin/posts/{id}/edit</c>.
/// A sent form that has a problem comes back with the values and the problems; a saved one goes on to the list.
/// </summary>
internal sealed class FormEndpoints<T, TContext>
    where T : class
    where TContext : DbContext
{
    private const string View = "/Views/SuperAdminPanel/Form.cshtml";
    private const string FlashSuccess = "SuperAdmin.Flash.Success";

    private readonly ResourceInfo _info;
    private readonly Grid<T> _grid;
    private readonly FormEngine<T> _engine;
    private readonly Resource<T, TContext>.Hooks _hooks;
    private readonly bool _hasShow;

    public FormEndpoints(ResourceInfo info, Grid<T> grid, Form<T> form, Resource<T, TContext>.Hooks hooks, bool hasShow = false)
    {
        _info = info;
        _grid = grid;
        _engine = new FormEngine<T>(form);
        _hooks = hooks;
        _hasShow = hasShow;
    }

    private Form<T> Form => _engine.Form;

    public static string EditPath(ResourceInfo info, string key) => info.Path + "/" + Uri.EscapeDataString(key) + "/edit";

    public void Map(IEndpointRouteBuilder endpoints)
    {
        if (Form.CanCreate)
        {
            endpoints.MapGet(_info.Path + "/create", Guarded(context => CreateAsync(context, posted: false))).WithDisplayName("New " + _info.Title);
            endpoints.MapPost(_info.Path + "/create", Guarded(context => CreateAsync(context, posted: true))).WithDisplayName("Save new " + _info.Title);
        }

        if (Form.CanEdit && _grid.Keys.Exist)
        {
            endpoints.MapGet(_info.Path + "/{id}/edit", Guarded(context => EditAsync(context, posted: false))).WithDisplayName("Edit " + _info.Title);
            endpoints.MapPost(_info.Path + "/{id}/edit", Guarded(context => EditAsync(context, posted: true))).WithDisplayName("Save " + _info.Title);
        }
    }

    /// <summary>The same guard as the list: the user, the permission of the path, then the antiforgery token of a sent form.</summary>
    private RequestDelegate Guarded(Func<PanelContext, Task> run) => async http =>
    {
        var current = http.RequestServices.GetRequiredService<ICurrentAdmin>();
        var user = await current.GetAsync(http.RequestAborted);
        if (user is null || !await current.CanAccessUrlAsync(http.Request.Path, http.Request.Method))
        {
            http.Response.StatusCode = user is null ? StatusCodes.Status401Unauthorized : StatusCodes.Status403Forbidden;
            return;
        }

        if (HttpMethods.IsPost(http.Request.Method) && !await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http))
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            await http.Response.WriteAsync("This page is out of date. Go back, load it again and send the form again.", http.RequestAborted);
            return;
        }

        await run(new PanelContext(http, user) { KeepsHistory = _info.KeepsHistory });
    };

    private async Task CreateAsync(PanelContext context, bool posted)
    {
        context.IsNew = true;
        var database = context.Get<TContext>();
        var row = Activator.CreateInstance<T>();
        _engine.ApplyDefaults(row);
        var request = await RequestAsync(context, database, posted, isNew: true);
        if (!posted)
        {
            await ShowAsync(row, request, null);
            return;
        }

        await SaveAsync(row, request, () => database.Set<T>().Add(row));
    }

    private async Task EditAsync(PanelContext context, bool posted)
    {
        var database = context.Get<TContext>();
        var key = context.Http.GetRouteValue("id") as string ?? "";
        var match = _grid.Keys.Match(new[] { key });
        T? row = null;
        if (match is not null)
        {
            var rows = Form.Includes.Distinct().Aggregate(GridList<T>.Base(_grid, database.Set<T>(), context).AsTracking(), (query, path) => query.Include(path));
            row = await (Form.Includes.Count > 1 ? rows.AsSplitQuery() : rows).FirstOrDefaultAsync(match, context.Cancelled);
        }

        if (row is null)
        {
            context.Http.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Http.Response.WriteAsync("This row does not exist, or it was deleted.", context.Cancelled);
            return;
        }

        var request = await RequestAsync(context, database, posted, isNew: false);
        if (!posted)
        {
            await ShowAsync(row, request, null);
            return;
        }

        await SaveAsync(row, request, null);
    }

    private async Task<FormRequest> RequestAsync(PanelContext context, TContext database, bool posted, bool isNew)
    {
        var form = posted ? await context.Http.Request.ReadFormAsync(context.Cancelled) : null;
        return new FormRequest(context, database, form, isNew, context.Get<IOptions<SuperAdminPanelOptions>>().Value.FilesUrl);
    }

    private async Task SaveAsync(T row, FormRequest request, Action? add)
    {
        var context = request.Context;
        var store = context.Get<IPanelFileStore>();
        var log = context.Get<ILoggerFactory>().CreateLogger("SuperAdmin.Panel");
        try
        {
            await _engine.ReadAsync(row, request, "");
        }
        catch (PanelRefusedException refused)
        {
            await ShowAsync(row, request, refused.Message);
            return;
        }

        if (request.Problems.Count > 0)
        {
            await ShowAsync(row, request, null);
            return;
        }

        var database = request.Database;
        try
        {
            await request.StoreAsync(store);
            add?.Invoke();
            await _hooks.SavingAsync(row, context);
            await database.SaveChangesAsync(context.Cancelled);
        }
        catch (Exception error) when (error is PanelRefusedException or DbUpdateException)
        {
            await request.ForgetAsync(store, request.Stored, log);
            database.ChangeTracker.Clear();
            var message = error switch
            {
                PanelRefusedException refused => refused.Message,
                DbUpdateConcurrencyException => "Someone else changed this row meanwhile. Open it again to see the change, then make yours.",
                _ => "The database did not save the row. A value may be in use already, or another row may still refer to it.",
            };
            if (error is DbUpdateException and not DbUpdateConcurrencyException)
            {
                log.LogWarning(error, "A row of {Resource} could not be saved.", _info.Slug);
            }

            await ShowAsync(row, request, message);
            return;
        }
        catch
        {
            await request.ForgetAsync(store, request.Stored, log);
            throw;
        }

        await request.ForgetReplacedAsync(store, log);
        await _hooks.SavedAsync(row, context);

        var flash = context.Get<ITempDataDictionaryFactory>().GetTempData(context.Http);
        flash[FlashSuccess] = request.IsNew ? "Saved. The row is added." : "Saved.";
        flash.Save();
        var pathBase = request.PathBase;
        var next = request.Value("_after") switch
        {
            "edit" when Form.CanEdit && _grid.Keys.Exist => pathBase + EditPath(_info, _grid.Keys.Of(row)),
            "create" when Form.CanCreate => pathBase + _info.Path + "/create",
            _ => Back(request.Value("_back"), pathBase),
        };
        context.Http.Response.StatusCode = StatusCodes.Status303SeeOther;
        context.Http.Response.Headers.Location = next;
    }

    /// <summary>The list, with the query that it had when the admin left it. Any other URL is refused, so a form can't send the admin away.</summary>
    private string Back(string? url, string pathBase)
    {
        var list = pathBase + _info.Path;
        return url is not null && (url == list || url.StartsWith(list + "?", StringComparison.Ordinal)) && !url.Contains('\\') ? url : list;
    }

    private async Task ShowAsync(T row, FormRequest request, string? message)
    {
        var context = request.Context;
        var http = context.Http;
        var pathBase = request.PathBase;
        var tokens = context.Get<IAntiforgery>().GetAndStoreTokens(http);
        var current = context.Get<ICurrentAdmin>();
        var html = await _engine.HtmlAsync(row, request, "");
        var referer = request.Posted is null ? http.Request.Headers.Referer.ToString() : request.Value("_back");
        if (referer is not null && Uri.TryCreate(referer, UriKind.Absolute, out var from) && from.Authority == http.Request.Host.Value)
        {
            referer = from.PathAndQuery;
        }

        var model = new FormView
        {
            Title = _info.Title,
            IsNew = request.IsNew,
            ListUrl = pathBase + _info.Path,
            ActionUrl = pathBase + http.Request.Path.Value,
            TokenName = tokens.FormFieldName,
            Token = tokens.RequestToken!,
            Html = html,
            BackUrl = Back(referer, pathBase),
            Message = message ?? (request.Problems.Count > request.ProblemsShown ? string.Join(" ", request.Problems.Values.Distinct()) : null),
            Problems = request.Problems.Count,
            CanContinue = Form.CanEdit && _grid.Keys.Exist,
            CanAddAnother = Form.CanCreate && await current.CanAccessUrlAsync(_info.Path + "/create", "POST"),
            ViewUrl = !request.IsNew && _hasShow ? await PanelGuard.UrlIfAllowedAsync(context, PanelSite.ShowPath(_info, _grid.Keys.Of(row))) : null,
        };

        if (request.Posted is not null)
        {
            http.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        var flash = context.Get<ITempDataDictionaryFactory>().GetTempData(http);
        http.Response.OnStarting(() =>
        {
            flash.Save();
            return Task.CompletedTask;
        });
        var result = new ViewResult
        {
            ViewName = View,
            ViewData = new ViewDataDictionary<FormView>(context.Get<IModelMetadataProvider>(), new ModelStateDictionary()) { Model = model },
            TempData = flash,
        };
        await result.ExecuteResultAsync(new ActionContext(http, http.GetRouteData(), new ActionDescriptor()));
    }
}
