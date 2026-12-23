using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace SuperAdmin.Panel.Internal;

/// <summary>The rows that one request of a list asks for.</summary>
internal sealed class GridList<T>
    where T : class
{
    private static readonly (string Key, string Label, FilterKind Kind)[] GroupKinds =
    {
        ("is", "is", FilterKind.Equal),
        ("not", "is not", FilterKind.NotEqual),
        ("above", "is above", FilterKind.Above),
        ("below", "is below", FilterKind.Below),
        ("contains", "contains", FilterKind.Like),
        ("starts", "starts with", FilterKind.StartsWith),
        ("ends", "ends with", FilterKind.EndsWith),
    };

    private readonly Grid<T> _grid;
    private readonly DbSet<T> _set;
    private readonly PanelContext _context;
    private readonly bool _decimalAsDouble;

    public GridList(Grid<T> grid, DbSet<T> set, PanelContext context, ListState state)
    {
        _grid = grid;
        _set = set;
        _context = context;
        State = state;
        Columns = ShownColumns();
        _decimalAsDouble = Conditions.SortsDecimalsAsDouble(set.GetService<ICurrentDbContext>().Context);
    }

    public ListState State { get; }

    /// <summary>The columns that the admin chose, in the order of the grid.</summary>
    public IReadOnlyList<GridColumn<T>> Columns { get; }

    public List<FilterView> Filters { get; } = new();

    /// <summary>The rows that the tab, the search and the filters leave, without an order.</summary>
    public IQueryable<T> Rows { get; private set; } = Enumerable.Empty<T>().AsQueryable();

    /// <summary>The column that the admin sorts by.</summary>
    public (GridColumn<T> Column, bool Descending)? SortedBy { get; private set; }

    /// <summary>The rows of the grid's own query, for reading.</summary>
    public static IQueryable<T> Base(Grid<T> grid, DbSet<T> set, PanelContext context) =>
        grid.Queries.Aggregate(set.AsQueryable(), (rows, query) => query(rows, context));

    public static IQueryable<T> WithRelationships(Grid<T> grid, IQueryable<T> rows)
    {
        rows = grid.Includes.Aggregate(rows, (query, path) => query.Include(path));

        // Two lists of one row would multiply its rows in a single query.
        return grid.Includes.Count > 1 ? rows.AsSplitQuery() : rows;
    }

    public async Task ReadAsync()
    {
        var rows = Base(_grid, _set, _context).AsNoTracking();
        var tab = _grid.Filters.Tabs.FirstOrDefault(t => t.Key == State.Get(ListState.Tab));
        if (tab.Query is not null)
        {
            rows = tab.Query(rows);
        }

        rows = Search(rows);
        var isWrong = false;
        foreach (var filter in _grid.Filters.Inputs)
        {
            var view = await ViewAsync(filter);
            Filters.Add(view);
            var filtered = Apply(rows, filter, view, out var problem);
            if (filtered is null)
            {
                view.Problem = problem;
                isWrong = true;
                continue;
            }

            rows = filtered;
        }

        Rows = isWrong ? rows.Where(_ => false) : rows;

        var sort = State.Get(ListState.Sort);
        var column = _grid.Columns.FirstOrDefault(c => c.SortExpression is not null && c.Key == sort.TrimStart('-'));
        SortedBy = column is null ? null : (column, sort.StartsWith('-'));
    }

    /// <summary>True while the rows are in the order that the admin saved, and all rows of the page belong to it.</summary>
    public bool IsInSavedOrder => _grid.OrderField is not null && SortedBy is null;

    public IQueryable<T> Ordered(IQueryable<T> rows)
    {
        IOrderedQueryable<T>? ordered = null;
        if (SortedBy is { } sorted)
        {
            return _grid.Keys.ThenBy(Conditions.Order(null, rows, sorted.Column.SortExpression!, sorted.Descending, _decimalAsDouble), rows, sorted.Descending);
        }

        if (_grid.OrderField is { } position)
        {
            ordered = Conditions.Order(null, rows, position.Expression, false, _decimalAsDouble);
            return _grid.Keys.ThenBy(ordered, rows, false);
        }

        foreach (var (by, isDescending) in _grid.Orders)
        {
            ordered = Conditions.Order(ordered, rows, by, isDescending, _decimalAsDouble);
        }

        return _grid.Keys.ThenBy(ordered, rows, _grid.Orders.Count == 0 || _grid.Orders[^1].Descending);
    }

    public async Task<decimal> SumAsync(GridColumn<T> column)
    {
        var row = Expression.Parameter(typeof(T), "row");
        var number = Rebind.Body(column.Path!.Expression, row);
        var type = Nullable.GetUnderlyingType(number.Type) ?? number.Type;
        if (type == typeof(double) || type == typeof(float))
        {
            var sum = await Rows.Select(Cast<double?>()).SumAsync(_context.Cancelled) ?? 0;
            return double.IsFinite(sum) && Math.Abs(sum) < 7.9e27 ? (decimal)sum : 0;
        }

        return type == typeof(decimal) || type == typeof(ulong)
            ? await Rows.Select(Cast<decimal?>()).SumAsync(_context.Cancelled) ?? 0
            : await Rows.Select(Cast<long?>()).SumAsync(_context.Cancelled) ?? 0;

        Expression<Func<T, TSum>> Cast<TSum>() => Expression.Lambda<Func<T, TSum>>(number.Type == typeof(TSum) ? number : Expression.Convert(number, typeof(TSum)), row);
    }

    private List<GridColumn<T>> ShownColumns()
    {
        var chosen = _grid.HasColumnMenu && State.Has(ListState.Columns) ? State.All(ListState.Columns) : Array.Empty<string>();
        var shown = chosen.Length == 0 ? new List<GridColumn<T>>() : _grid.Columns.Where(c => chosen.Contains(c.Key)).ToList();
        return shown.Count > 0 ? shown : _grid.Columns.Where(c => !c.IsHidden).ToList();
    }

    private IQueryable<T> Search(IQueryable<T> rows)
    {
        var text = State.Get(ListState.Search);
        var columns = _grid.Columns.Where(c => c.IsSearchable).ToList();
        if (text.Length == 0 || columns.Count == 0)
        {
            return rows;
        }

        var row = Expression.Parameter(typeof(T), "row");
        var matches = columns.Select(c => c.SearchCondition(row, text)).OfType<Expression>().ToList();
        return matches.Count == 0 ? rows.Where(_ => false) : rows.Where(Expression.Lambda<Func<T, bool>>(Conditions.Any(matches), row));
    }

    private async Task<FilterView> ViewAsync(GridFilterInput<T> filter)
    {
        var name = ListState.FilterPrefix + filter.Key;
        var type = Nullable.GetUnderlyingType(filter.Type) ?? filter.Type;
        var selected = filter.Kind is FilterKind.In or FilterKind.NotIn ? State.All(name) : new[] { State.Get(name) };
        var choices = filter.Choices is null
            ? null
            : (await filter.Choices.LoadAsync(_context))
                .Select(o => (Value: ValueText.Write(o.Value), o.Label))
                .Select(o => new ChoiceView(o.Value, o.Label, selected.Contains(o.Value, StringComparer.OrdinalIgnoreCase)))
                .ToList();
        var isPart = filter.Kind is FilterKind.Day or FilterKind.Month or FilterKind.Year;
        var operators = filter.Kind == FilterKind.Group ? Operators(type, State.Get(name + ".how")) : null;
        return new FilterView
        {
            Name = name,
            Label = filter.Label,
            Input = filter.Kind switch
            {
                FilterKind.Between => "range",
                FilterKind.Group => "group",
                FilterKind.In or FilterKind.NotIn => "checkboxes",
                _ => choices is null ? "text" : "select",
            },
            Type = isPart ? "number"
                : filter.Kind == FilterKind.Time || type == typeof(TimeOnly) ? "time"
                : ValueText.IsDate(type) ? "date"
                : ValueText.IsNumber(type) ? "number"
                : "text",
            Step = isPart || !ValueText.IsNumber(type) || ValueText.IsWhole(type) ? null : "any",
            Min = isPart ? "1" : null,
            Max = filter.Kind switch { FilterKind.Day => "31", FilterKind.Month => "12", FilterKind.Year => "9999", _ => null },
            Value = filter.Kind is FilterKind.Between or FilterKind.In or FilterKind.NotIn ? "" : State.Get(name),
            From = filter.Kind == FilterKind.Between ? State.Get(name + ".from") : "",
            To = filter.Kind == FilterKind.Between ? State.Get(name + ".to") : "",
            Help = filter.HelpText,
            IsHidden = filter.IsHidden,
            IsSelector = filter.IsSelector,
            Heading = filter.Heading,
            Choices = choices,
            Operators = operators,
        };
    }

    private static List<ChoiceView> Operators(Type type, string chosen)
    {
        var isText = type == typeof(string);
        var hasOrder = ValueText.IsNumber(type) || ValueText.IsDate(type);
        return GroupKinds
            .Where(g => g.Kind is FilterKind.Equal or FilterKind.NotEqual || (g.Kind is FilterKind.Above or FilterKind.Below ? hasOrder : isText))
            .Select(g => new ChoiceView(g.Key, g.Label, g.Key == chosen))
            .ToList();
    }

    /// <summary>The rows that the filter leaves, or null when its value can't be read.</summary>
    private IQueryable<T>? Apply(IQueryable<T> rows, GridFilterInput<T> filter, FilterView view, out string problem)
    {
        problem = "";
        if (!view.IsFilled)
        {
            return rows;
        }

        if (filter.Query is not null)
        {
            return filter.Query(rows, view.Value);
        }

        var row = Expression.Parameter(typeof(T), "row");
        var field = Rebind.Body(filter.Path!.Expression, row);
        var property = filter.Path.Property;
        Expression? condition;
        switch (filter.Kind)
        {
            case FilterKind.Between:
                condition = Conditions.Between(field, property, view.From, view.To, out problem);
                break;
            case FilterKind.In or FilterKind.NotIn:
                var parts = new List<Expression>();
                foreach (var choice in view.Choices!.Where(c => c.IsSelected))
                {
                    var part = Conditions.For(filter.Kind == FilterKind.In ? FilterKind.Equal : FilterKind.NotEqual, field, property, choice.Value, out problem);
                    if (part is null)
                    {
                        return null;
                    }

                    parts.Add(part);
                }

                condition = filter.Kind == FilterKind.In ? Conditions.Any(parts) : Conditions.All(parts);
                break;
            case FilterKind.Group:
                var how = view.Operators!.FirstOrDefault(o => o.IsSelected) ?? view.Operators![0];
                condition = Conditions.For(GroupKinds.Single(g => g.Key == how.Value).Kind, field, property, view.Value, out problem);
                break;
            default:
                condition = Conditions.For(filter.Kind, field, property, view.Value, out problem);
                break;
        }

        return condition is null ? null : rows.Where(Expression.Lambda<Func<T, bool>>(condition, row));
    }

    /// <summary>The choices of the columns, for the menus of the cells and the labels of their values.</summary>
    public static async Task<Dictionary<string, IReadOnlyList<PanelOption>>> OptionsAsync(Grid<T> grid, PanelContext context)
    {
        var options = new Dictionary<string, IReadOnlyList<PanelOption>>();
        foreach (var column in grid.Columns.Where(c => c.EditOptions is not null))
        {
            options[column.Key] = await column.EditOptions!.LoadAsync(context);
        }

        return options;
    }

    public static string OptionsJson(Grid<T> grid, Dictionary<string, IReadOnlyList<PanelOption>> options) =>
        JsonSerializer.Serialize(options.ToDictionary(
            o => o.Key,
            o => (CanBeEmpty(grid.Columns.First(c => c.Key == o.Key)) ? new[] { new[] { "", "" } } : Array.Empty<string[]>())
                .Concat(o.Value.Select(v => new[] { ValueText.Write(v.Value), v.Label }))));

    private static bool CanBeEmpty(GridColumn<T> column) => column.Edit is CellEdit.Select or CellEdit.Radio && column.EditFields[0].Property.IsNullable;
}
