using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.History;

namespace SuperAdmin.Panel.Internal;

/// <param name="Slug">The path of the resource in the panel, such as <c>posts</c>.</param>
/// <param name="Title">Its name for the admin.</param>
/// <param name="Path">Its path in the application, such as <c>/admin/posts</c>.</param>
internal sealed record ResourceInfo(string Slug, string Title, string Path)
{
    /// <summary>All resources of the panel, so a page can link to the detail page of a related row.</summary>
    public PanelSite Site { get; init; } = new();

    /// <summary>Whether the change history keeps the changes of the resource.</summary>
    public bool KeepsHistory { get; init; } = true;
}

/// <summary>
/// The endpoints of a list. Each change has a path of its own, so permissions can allow one without the other:
/// <c>GET /admin/posts</c>, <c>GET .../export</c>, <c>POST .../delete</c>, <c>.../inline</c>, <c>.../order</c> and <c>.../actions/{key}</c>.
/// </summary>
internal sealed class ListEndpoints<T, TContext>
    where T : class
    where TContext : DbContext
{
    private const string View = "/Views/SuperAdminPanel/Grid.cshtml";

    // The names that the layout of SuperAdmin.Rbac reads.
    private const string FlashSuccess = "SuperAdmin.Flash.Success";

    /// <summary>Rows without numbers of their own get them when the admin saves an order, in lists up to this length.</summary>
    private const int MostRenumbered = 5000;

    private readonly ResourceInfo _info;
    private readonly Grid<T> _grid;
    private readonly Resource<T, TContext>.Hooks _hooks;
    private readonly Tree<T>? _tree;

    public ListEndpoints(ResourceInfo info, Grid<T> grid, Resource<T, TContext>.Hooks hooks, Tree<T>? tree = null)
    {
        _info = info;
        _grid = grid;
        _hooks = hooks;
        _tree = tree;
    }

    public void Map(IEndpointRouteBuilder endpoints)
    {
        // A tree replaces the list: of its endpoints only delete stays.
        if (_tree is not null)
        {
            if (_grid.CanDelete)
            {
                endpoints.MapPost(_info.Path + "/delete", Guarded(DeleteAsync)).WithDisplayName("Delete " + _info.Title);
            }

            return;
        }

        // The descriptor makes the list a page for the Routes page and for "superadmin menu".
        Name(endpoints.MapGet(_info.Path, Guarded(ShowAsync)), _info.Title)
            .WithMetadata(new ActionDescriptor { DisplayName = _info.Title });
        if (_grid.CanExport)
        {
            Name(endpoints.MapGet(_info.Path + "/export", Guarded(ExportAsync)), "Export " + _info.Title);
        }

        if (_grid.CanDelete)
        {
            Name(endpoints.MapPost(_info.Path + "/delete", Guarded(DeleteAsync)), "Delete " + _info.Title);
        }

        if (_grid.Columns.Any(c => c.Edit != CellEdit.None))
        {
            Name(endpoints.MapPost(_info.Path + "/inline", Guarded(EditAsync)), "Edit in the list of " + _info.Title);
        }

        if (_grid.OrderField is not null)
        {
            Name(endpoints.MapPost(_info.Path + "/order", Guarded(OrderAsync)), "Order " + _info.Title);
        }

        foreach (var action in _grid.Actions)
        {
            Name(endpoints.MapPost(_info.Path + "/actions/" + action.Key, Guarded(context => ActAsync(action, context))), action.Title + " " + _info.Title);
        }

        static IEndpointConventionBuilder Name(IEndpointConventionBuilder endpoint, string name) => endpoint.WithDisplayName(name);
    }

    /// <summary>
    /// The guard of SuperAdmin.Rbac checks the request first. This check stands on its own, so a list is never open when an
    /// application leaves the guard out or narrows it to other paths.
    /// </summary>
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
            await RefuseAsync(http, "This page is out of date. Load it again.", StatusCodes.Status400BadRequest);
            return;
        }

        try
        {
            await run(new PanelContext(http, user) { KeepsHistory = _info.KeepsHistory });
        }
        catch (PanelRefusedException refused) when (!http.Response.HasStarted)
        {
            await RefuseAsync(http, refused.Message);
        }
    };

    private async Task ShowAsync(PanelContext context)
    {
        var http = context.Http;
        var pathBase = http.Request.PathBase.Value ?? "";
        var state = new ListState(http.Request, pathBase + _info.Path);
        var list = new GridList<T>(_grid, context.Get<TContext>().Set<T>(), context, state);
        await list.ReadAsync();

        var total = await list.Rows.CountAsync(context.Cancelled);
        var size = !_grid.HasPages ? RowKeys<T>.Most : _grid.SizeChoices.Contains(state.Number(ListState.Size)) ? state.Number(ListState.Size) : _grid.RowsPerPage;
        var pages = Math.Max(1, (total + size - 1) / size);
        var page = Math.Clamp(state.Number(ListState.Page), 1, pages);
        var rows = await GridList<T>.WithRelationships(_grid, list.Ordered(list.Rows)).Skip((page - 1) * size).Take(size).ToListAsync(context.Cancelled);

        var canEdit = _grid.Columns.Any(c => c.Edit != CellEdit.None) && await CanAsync(context, "/inline");
        var options = await GridList<T>.OptionsAsync(_grid, context);
        var cells = Renderer(context, canEdit, options);
        var actions = new List<ActionView>();
        foreach (var action in _grid.Actions)
        {
            if (await CanAsync(context, "/actions/" + action.Key))
            {
                actions.Add(await ViewAsync(action, context));
            }
        }

        var views = new List<RowView>(rows.Count);
        foreach (var row in rows)
        {
            views.Add(new RowView(
                _grid.Keys.Of(row),
                list.Columns.Select(c => cells.Html(c, row)).ToList(),
                await OpenableAsync(context, _grid.RowEditUrl?.Invoke(row)),
                await OpenableAsync(context, _grid.RowShowUrl?.Invoke(row)),
                _grid.Actions.Where(a => a.Scope == ActionFor.Row && a.Condition?.Invoke(row) != false).Select(a => a.Key).ToHashSet()));
        }

        List<string?>? totals = null;
        if (list.Columns.Any(c => c.HasTotal))
        {
            totals = new List<string?>();
            foreach (var column in list.Columns)
            {
                totals.Add(column.HasTotal ? CellRenderer<T>.Total(column, await list.SumAsync(column)) : null);
            }
        }

        var canOrder = _grid.OrderField is not null && await CanAsync(context, "/order");
        var tokens = http.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(http);
        var tab = state.Get(ListState.Tab);
        var model = new GridPage
        {
            Title = _info.Title,
            ListUrl = pathBase + _info.Path,
            ActionUrl = pathBase + _info.Path,
            State = state,
            TokenName = tokens.FormFieldName,
            Token = tokens.RequestToken!,
            HeaderHtml = _grid.HeaderContent is { } header ? ValueText.Html(await header(list.Rows, context)) : null,
            FooterHtml = _grid.FooterContent is { } footer ? ValueText.Html(await footer(list.Rows, context)) : null,
            Columns = list.Columns.Select(c => Heading(c, list)).ToList(),
            Rows = views,
            Totals = totals,
            Filters = list.Filters,
            Tabs = _grid.Filters.Tabs.Count == 0
                ? Array.Empty<(string, string, bool)>()
                : _grid.Filters.Tabs.Select(t => (t.Label, state.Url(ListState.Tab, t.Key), t.Key == tab))
                    .Prepend(("All", state.Url(ListState.Tab), _grid.Filters.Tabs.All(t => t.Key != tab))).ToList(),
            ColumnMenu = _grid.HasColumnMenu ? _grid.Columns.Select(c => (c.Key, c.Title, list.Columns.Contains(c))).ToList() : Array.Empty<(string, string, bool)>(),
            Actions = actions,
            Total = total,
            Page = page,
            Pages = pages,
            Size = size,
            Sizes = _grid.SizeChoices,
            HasPages = _grid.HasPages,
            HasSearch = _grid.Columns.Any(c => c.IsSearchable),
            SearchHint = "Search " + string.Join(", ", _grid.Columns.Where(c => c.IsSearchable).Select(c => c.Title.ToLowerInvariant())),
            CreateUrl = await OpenableAsync(context, _grid.NewUrl),
            ExportUrl = _grid.CanExport && await CanAsync(context, "/export", "GET") ? state.UrlOf(pathBase + _info.Path + "/export") : null,
            CanDelete = _grid.CanDelete && await CanAsync(context, "/delete"),
            CanOrder = canOrder && list.IsInSavedOrder,
            OrderUrl = canOrder && !list.IsInSavedOrder ? state.Url(ListState.Sort) : null,
            HasFixedHeader = _grid.HasFixedHeader,
            FixedColumns = _grid.FixedColumns,
            OpensOnDoubleClick = _grid.OpensOnDoubleClick,
            HasHotKeys = _grid.HasHotKeys,
            OptionsJson = canEdit ? GridList<T>.OptionsJson(_grid, options) : "{}",
        };

        // What the filters of MVC do for a controller: the message of the last action shows once.
        var flash = http.RequestServices.GetRequiredService<ITempDataDictionaryFactory>().GetTempData(http);
        http.Response.OnStarting(() =>
        {
            flash.Save();
            return Task.CompletedTask;
        });
        var result = new ViewResult
        {
            ViewName = View,
            ViewData = new ViewDataDictionary<GridPage>(http.RequestServices.GetRequiredService<IModelMetadataProvider>(), new ModelStateDictionary()) { Model = model },
            TempData = flash,
        };
        await result.ExecuteResultAsync(new ActionContext(http, http.GetRouteData(), new ActionDescriptor()));
    }

    private static HeadingView Heading(GridColumn<T> column, GridList<T> list)
    {
        var sorted = list.SortedBy is { } by && by.Column == column ? (by.Descending ? "descending" : "ascending") : null;
        var next = sorted switch { null => column.Key, "ascending" => "-" + column.Key, _ => "" };
        return new HeadingView(
            column.Key,
            column.Title,
            column.HelpText,
            column.SortExpression is null ? null : list.State.Url(ListState.Sort, next),
            sorted,
            column.IsNumber,
            list.Filters.FirstOrDefault(f => f.Heading == column.Key));
    }

    private static async Task<ActionView> ViewAsync(PanelAction<T> action, PanelContext context)
    {
        var fields = new List<ActionFieldView>(action.Fields.Count);
        var defaults = action.Fields.Count > 0 ? Activator.CreateInstance(action.Fields[0].Property.ReflectedType!) : null;
        foreach (var field in action.Fields)
        {
            var value = ValueText.Write(field.Property.GetValue(defaults));
            var choices = field.Options is null
                ? null
                : (await field.Options.LoadAsync(context)).Select(o => new ChoiceView(ValueText.Write(o.Value), o.Label, ValueText.Write(o.Value) == value)).ToList();
            fields.Add(new ActionFieldView(field, value, choices));
        }

        return new ActionView(action.Key, action.Title, action.Scope, action.IconClass, action.IsDanger, action.Question, fields);
    }

    private async Task ExportAsync(PanelContext context)
    {
        var http = context.Http;
        var state = new ListState(http.Request, _info.Path);
        var set = context.Get<TContext>().Set<T>();
        var list = new GridList<T>(_grid, set, context, state);
        await list.ReadAsync();
        var rows = list.Ordered(list.Rows);
        var keys = http.Request.Query["ids"].OfType<string>().Where(k => k.Length > 0).ToList();
        if (keys.Count > 0)
        {
            var match = _grid.Keys.Match(keys);
            rows = list.Ordered(match is null ? list.Rows.Where(_ => false) : list.Rows.Where(match));
        }
        else if (state.Number(ListState.Page) is > 0 and var page)
        {
            var size = _grid.SizeChoices.Contains(state.Number(ListState.Size)) ? state.Number(ListState.Size) : _grid.RowsPerPage;
            rows = (IOrderedQueryable<T>)rows.Skip((int)Math.Min((page - 1L) * size, int.MaxValue)).Take(size);
        }

        var cells = Renderer(context, canEdit: false, await GridList<T>.OptionsAsync(_grid, context));
        var lines = GridList<T>.WithRelationships(_grid, rows).AsAsyncEnumerable();
        await RowExport.WriteAsync(
            http,
            http.Request.Query["format"] == "xlsx",
            _info.Slug.Replace('/', '-'),
            _info.Title,
            list.Columns.Select(c => c.Title).ToList(),
            lines,
            row => list.Columns.Select(c => cells.Text(c, row)));
    }

    private async Task DeleteAsync(PanelContext context)
    {
        var form = await context.Http.Request.ReadFormAsync(context.Cancelled);
        var database = context.Get<TContext>();
        var rows = await RowsAsync(form, database, context);
        if (_tree is not null)
        {
            // The rows below a deleted row go with it, the deepest first.
            var all = await TreeRows<T>.Base(_tree, database, context).AsTracking().ToListAsync(context.Cancelled);
            rows = TreeRows<T>.Below(_tree, rows, all).Concat(rows).ToList();
        }

        await _hooks.DeletingAsync(rows, context);
        _hooks.Remove(database, rows);
        try
        {
            if (_info.KeepsHistory && context.Services.GetService<IChangeHistory>() is { } history)
            {
                await history.IncludeDependentsAsync(database, context.Cancelled);
            }

            await database.SaveChangesAsync(context.Cancelled);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new PanelRefusedException("One of the rows changed meanwhile, so nothing was deleted. Load the page again.");
        }
        catch (DbUpdateException error)
        {
            Log(context).LogWarning(error, "The rows of {Resource} could not be deleted.", _info.Slug);
            throw new PanelRefusedException("Nothing was deleted, because other data still refers to " + (rows.Count == 1 ? "this row." : "one of these rows."));
        }

        await _hooks.DeletedAsync(rows, context);
        await DoneAsync(context, rows.Count == 1 ? "Deleted." : $"{rows.Count} rows deleted.", null, false);
    }

    private async Task ActAsync(PanelAction<T> action, PanelContext context)
    {
        var form = await context.Http.Request.ReadFormAsync(context.Cancelled);
        var database = context.Get<TContext>();
        IReadOnlyList<T> rows = action.Scope == ActionFor.Grid ? Array.Empty<T>() : await RowsAsync(form, database, context);
        if (action.Scope == ActionFor.Row && (rows.Count != 1 || action.Condition?.Invoke(rows[0]) == false))
        {
            throw new PanelRefusedException("This is not possible for the row any more. Load the page again.");
        }

        var (result, problems) = await action.RunAsync(rows, form, context);
        if (problems is not null)
        {
            context.Http.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            await context.Http.Response.WriteAsJsonAsync(new { problems }, context.Cancelled);
            return;
        }

        if (result!.IsRefused)
        {
            throw new PanelRefusedException(result.Message!);
        }

        await DoneAsync(context, result.Message, result.Url is null ? null : ValueText.AppUrl(result.Url, context.Http.Request.PathBase.Value ?? ""), result.IsDialog);
    }

    private async Task EditAsync(PanelContext context)
    {
        var form = await context.Http.Request.ReadFormAsync(context.Cancelled);
        var column = _grid.Columns.FirstOrDefault(c => c.Key == form["column"] && c.Edit != CellEdit.None)
                     ?? throw new PanelRefusedException("This value can't be changed in the list.");
        var database = context.Get<TContext>();
        var row = (await RowsAsync(form, database, context))[0];
        if (column.Edit == CellEdit.Order)
        {
            await MoveAsync(row, column.EditFields[0].Property, form["value"] == "up", database, context);
            return;
        }

        var field = column.EditFields.FirstOrDefault(f => f.Property.Name == form["field"]) ?? column.EditFields[0];
        var value = await ReadAsync(column, field.Property, row, form["value"].OfType<string>().ToArray(), context);
        database.Entry(row).Property(field.Property.Name).CurrentValue = value;
        await _hooks.SavingAsync(row, context);
        await SaveAsync(database, context);
        await _hooks.SavedAsync(row, context);

        // The change may show in other cells too, such as the category's name for its ID, so the whole row comes back.
        var key = _grid.Keys.Of(row);
        var shown = await GridList<T>.WithRelationships(_grid, GridList<T>.Base(_grid, database.Set<T>(), context)).AsNoTracking()
            .FirstOrDefaultAsync(_grid.Keys.Match(new[] { key })!, context.Cancelled);
        if (shown is null)
        {
            await context.Http.Response.WriteAsJsonAsync(new { reload = true, message = "Saved." }, context.Cancelled);
            return;
        }

        var cells = Renderer(context, canEdit: true, await GridList<T>.OptionsAsync(_grid, context));
        await context.Http.Response.WriteAsJsonAsync(
            new { message = "Saved.", cells = _grid.Columns.ToDictionary(c => c.Key, c => cells.Html(c, shown)) }, context.Cancelled);
    }

    /// <summary>Reads and checks a value that the admin entered in a cell.</summary>
    private static async Task<object?> ReadAsync(GridColumn<T> column, IProperty property, T row, string[] texts, PanelContext context)
    {
        var type = property.ClrType;
        object? value;
        if (column.Edit == CellEdit.Checkbox)
        {
            var items = new List<object?>();
            foreach (var text in texts.Where(t => t.Length > 0))
            {
                items.Add(Parse(ListEditor.ItemOf(type)!, text));
            }

            value = ListEditor.Make(type, items);
        }
        else
        {
            var text = ValueText.Clean(texts.FirstOrDefault());
            if (text.Length > 0)
            {
                value = Conditions.FitKind(Parse(type, text), property);
            }
            else if (property.IsNullable)
            {
                value = null;
            }
            else
            {
                throw new PanelRefusedException("Enter a value.");
            }
        }

        if (column.EditOptions is { } list)
        {
            var allowed = (await list.LoadAsync(context)).Select(o => ValueText.Write(o.Value)).ToHashSet();
            if ((column.Edit == CellEdit.Checkbox ? texts : new[] { ValueText.Write(value) }).Any(t => t.Length > 0 && !allowed.Contains(t)))
            {
                throw new PanelRefusedException("Choose one of the options.");
            }
        }

        if (value is string words && property.GetMaxLength() is { } most && words.Length > most)
        {
            throw new PanelRefusedException($"Enter at most {most.ToString(CultureInfo.InvariantCulture)} characters.");
        }

        if (property.PropertyInfo is { } member)
        {
            var results = new List<ValidationResult>();
            var validation = new ValidationContext(row, context.Services, null) { MemberName = member.Name, DisplayName = column.Path is null ? ValueText.TitleOf(member) : column.Title };
            if (!Validator.TryValidateValue(value!, validation, results, member.GetCustomAttributes<ValidationAttribute>(true)))
            {
                throw new PanelRefusedException(results[0].ErrorMessage ?? "This value can't be used.");
            }
        }

        return column.Check?.Invoke(row, value) is { Length: > 0 } problem ? throw new PanelRefusedException(problem) : value;

        static object? Parse(Type type, string text) =>
            ValueText.TryParse(type, text, out var value, out var problem) ? value : throw new PanelRefusedException(problem);
    }

    /// <summary>Swaps the row's number with that of the row before or after it.</summary>
    private async Task MoveAsync(T row, IProperty property, bool up, TContext database, PanelContext context)
    {
        var parameter = System.Linq.Expressions.Expression.Parameter(typeof(T), "row");
        var field = System.Linq.Expressions.Expression.Property(parameter, property.PropertyInfo!);
        var current = property.PropertyInfo!.GetValue(row);
        var number = Conditions.Value(current, property.ClrType);
        var beyond = up ? System.Linq.Expressions.Expression.LessThan(field, number) : System.Linq.Expressions.Expression.GreaterThan(field, number);
        var others = GridList<T>.Base(_grid, database.Set<T>(), context)
            .Where(System.Linq.Expressions.Expression.Lambda<Func<T, bool>>(beyond, parameter));
        var by = System.Linq.Expressions.Expression.Lambda(field, parameter);
        var other = await _grid.Keys.ThenBy(Conditions.Order(null, others, by, up, Conditions.SortsDecimalsAsDouble(database)), others, up).FirstOrDefaultAsync(context.Cancelled);
        if (other is null)
        {
            throw new PanelRefusedException(up ? "This row is the first." : "This row is the last.");
        }

        database.Entry(row).Property(property.Name).CurrentValue = property.PropertyInfo.GetValue(other);
        database.Entry(other).Property(property.Name).CurrentValue = current;
        await SaveAsync(database, context);
        await context.Http.Response.WriteAsJsonAsync(new { reload = true, message = "Moved." }, context.Cancelled);
    }

    /// <summary>
    /// Gives the rows of the page the numbers that they had, in their new order. When rows share a number, all rows of the list are
    /// numbered from 1, since the rows of other pages would mix with these otherwise.
    /// </summary>
    private async Task OrderAsync(PanelContext context)
    {
        var form = await context.Http.Request.ReadFormAsync(context.Cancelled);
        var database = context.Get<TContext>();
        var keys = Keys(form);
        var byKey = (await RowsAsync(form, database, context, includes: false)).ToDictionary(_grid.Keys.Of);
        var rows = keys.Select(k => byKey[k]).ToList();
        var property = _grid.OrderField!.Property!;
        var numbers = rows.Select(Number).Order().ToList();
        if (numbers.Distinct().Count() == numbers.Count)
        {
            Assign(rows, numbers);
        }
        else
        {
            var all = GridList<T>.Base(_grid, database.Set<T>(), context);
            if (await all.CountAsync(context.Cancelled) <= MostRenumbered)
            {
                var list = await _grid.Keys.ThenBy(Conditions.Order(null, all, _grid.OrderField.Expression, false, Conditions.SortsDecimalsAsDouble(database)), all, false).ToListAsync(context.Cancelled);
                var next = new Queue<T>(rows);
                Assign(list.Select(r => byKey.ContainsKey(_grid.Keys.Of(r)) ? next.Dequeue() : r).ToList(), Enumerable.Range(1, list.Count).Select(i => (long)i).ToList());
            }
            else
            {
                for (var i = 1; i < numbers.Count; i++)
                {
                    numbers[i] = Math.Max(numbers[i], numbers[i - 1] + 1);
                }

                Assign(rows, numbers);
            }
        }

        await SaveAsync(database, context);
        await DoneAsync(context, "The order is saved.", null, false);

        long Number(T row) => Convert.ToInt64(property.PropertyInfo!.GetValue(row), CultureInfo.InvariantCulture);

        void Assign(List<T> ordered, List<long> values)
        {
            for (var i = 0; i < ordered.Count; i++)
            {
                object number;
                try
                {
                    number = Convert.ChangeType(values[i], property.ClrType, CultureInfo.InvariantCulture);
                }
                catch (OverflowException)
                {
                    throw new PanelRefusedException("There are too many rows for the numbers of their order.");
                }

                database.Entry(ordered[i]).Property(property.Name).CurrentValue = number;
            }
        }
    }

    private static List<string> Keys(IFormCollection form) => form["ids"].OfType<string>().Where(k => k.Length > 0).Distinct().ToList();

    /// <summary>The rows that a request names, within the grid's own query. Refuses when one is gone.</summary>
    private async Task<List<T>> RowsAsync(IFormCollection form, TContext database, PanelContext context, bool includes = true)
    {
        var keys = Keys(form);
        var match = _grid.Keys.Match(keys) ?? throw new PanelRefusedException("Select the rows first.");
        var rows = GridList<T>.Base(_grid, database.Set<T>(), context).AsTracking().Where(match);
        var found = await (includes ? GridList<T>.WithRelationships(_grid, rows) : rows).ToListAsync(context.Cancelled);
        if (found.Count != keys.Count)
        {
            throw new PanelRefusedException(keys.Count == 1 ? "This row does not exist any more. Load the page again." : "Some of these rows do not exist any more. Load the page again.");
        }

        // In the order that the admin sees them.
        return found.OrderBy(r => keys.IndexOf(_grid.Keys.Of(r))).ToList();
    }

    private async Task SaveAsync(TContext database, PanelContext context)
    {
        try
        {
            await database.SaveChangesAsync(context.Cancelled);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new PanelRefusedException("Someone else changed this row meanwhile. Load the page again.");
        }
        catch (DbUpdateException error)
        {
            Log(context).LogWarning(error, "A change in the list of {Resource} could not be saved.", _info.Slug);
            throw new PanelRefusedException("The database did not accept this value. It may be in use already.");
        }
    }

    private static async Task DoneAsync(PanelContext context, string? message, string? url, bool isDialog)
    {
        if (message is not null && !isDialog)
        {
            var flash = context.Get<ITempDataDictionaryFactory>().GetTempData(context.Http);
            flash[FlashSuccess] = message;
            flash.Save();
        }

        await context.Http.Response.WriteAsJsonAsync(new { done = true, url, dialog = isDialog ? message : null }, context.Cancelled);
    }

    private static async Task RefuseAsync(HttpContext http, string message, int status = StatusCodes.Status422UnprocessableEntity)
    {
        http.Response.StatusCode = status;
        await http.Response.WriteAsJsonAsync(new { message }, http.RequestAborted);
    }

    private CellRenderer<T> Renderer(PanelContext context, bool canEdit, IReadOnlyDictionary<string, IReadOnlyList<PanelOption>> options) =>
        new(context.Http.Request.PathBase.Value ?? "", context.Get<IOptions<SuperAdminPanelOptions>>().Value.FilesUrl, canEdit, options);

    private Task<bool> CanAsync(PanelContext context, string path, string method = "POST") =>
        context.Get<ICurrentAdmin>().CanAccessUrlAsync(_info.Path + path, method);

    /// <summary>The URL with the application's base path, or null when the admin may not open it.</summary>
    private static async Task<string?> OpenableAsync(PanelContext context, string? url)
    {
        if (string.IsNullOrEmpty(url))
        {
            return null;
        }

        var link = ValueText.AppUrl(url, context.Http.Request.PathBase.Value ?? "");
        var path = url.StartsWith("~/", StringComparison.Ordinal) ? url[1..] : url;
        if (!path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal))
        {
            return link;
        }

        path = PathNormalizer.Normalize(path.Split('?', '#')[0]);
        return !context.Get<SuperAdminRequestClassifier>().IsInScope(path) || await context.Get<ICurrentAdmin>().CanAccessUrlAsync(path) ? link : null;
    }

    private static ILogger Log(PanelContext context) => context.Get<ILoggerFactory>().CreateLogger("SuperAdmin.Panel");
}
