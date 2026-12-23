using System.Linq.Expressions;
using System.Numerics;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Html;
using Microsoft.EntityFrameworkCore.Metadata;
using SuperAdmin.Panel.Internal;

namespace SuperAdmin.Panel;

/// <summary>
/// The list page of a resource. Without any column it shows the fields of the entity.
/// <code>
/// protected override void Grid(Grid&lt;Product&gt; grid)
/// {
///     grid.Column(p => p.Id).Sortable();
///     grid.Column(p => p.Name).Sortable().Searchable();
///     grid.Column(p => p.Category!.Name);
///     grid.Column(p => p.Tags.Select(t => t.Name), "Tags").Label();
///     grid.Sortable(p => p.Position);
///     grid.Filter(filter => filter.Between(p => p.Price));
/// }
/// </code>
/// A mistake, such as an option that does not fit the field, stops the application when it starts, with a message.
/// </summary>
public sealed class Grid<T>
    where T : class
{
    private static readonly Regex SecretName = new("password|passwd|secret|token|apikey", RegexOptions.IgnoreCase);

    private readonly IEntityType _entity;

    internal Grid(IEntityType entity)
    {
        _entity = entity;
        Filters = new GridFilter<T>(entity);
        Keys = new RowKeys<T>(entity);
    }

    internal RowKeys<T> Keys { get; }

    internal GridFilter<T> Filters { get; }

    internal List<GridColumn<T>> Columns { get; } = new();

    internal List<string> Includes { get; } = new();

    internal List<Func<IQueryable<T>, PanelContext, IQueryable<T>>> Queries { get; } = new();

    internal List<(LambdaExpression By, bool Descending)> Orders { get; } = new();

    /// <summary>The field that holds the order of the rows, when the admin can drag them.</summary>
    internal ValuePath<T>? OrderField { get; private set; }

    internal int RowsPerPage { get; private set; } = 20;

    internal IReadOnlyList<int> SizeChoices { get; private set; } = new[] { 10, 20, 30, 50, 100 };

    internal List<PanelAction<T>> Actions { get; } = new();

    internal Func<IQueryable<T>, PanelContext, Task<object?>>? HeaderContent { get; private set; }

    internal Func<IQueryable<T>, PanelContext, Task<object?>>? FooterContent { get; private set; }

    internal string? NewUrl { get; private set; }

    internal Func<T, string?>? RowEditUrl { get; private set; }

    internal Func<T, string?>? RowShowUrl { get; private set; }

    internal bool HasFixedHeader { get; private set; }

    internal (int First, int Last) FixedColumns { get; private set; }

    internal bool OpensOnDoubleClick { get; private set; }

    internal bool HasHotKeys { get; private set; }

    internal bool HasColumnMenu { get; private set; } = true;

    internal bool CanExport { get; private set; } = true;

    internal bool CanDelete { get; private set; } = true;

    internal bool HasPages { get; private set; } = true;

    /// <summary>
    /// Adds a column. The value is a field, a field of a relationship, or any expression of the row; the list loads the relationships
    /// that it reads. A plain field gets its title from <c>[Display(Name = "...")]</c> or from its name.
    /// </summary>
    public GridColumn<T, TValue> Column<TValue>(Expression<Func<T, TValue>> value, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        var path = ValuePath<T>.Of(_entity, value);
        title ??= path.Title();
        Load(path.Includes);
        return Add(new GridColumn<T, TValue>(this, KeyOf(path.Path ?? title), title, path, path.Read));
    }

    /// <summary>
    /// Adds a column with content of your own: text, which is escaped, or an <see cref="IHtmlContent"/>, which is not.
    /// Load the relationships that it reads with <see cref="Include"/>.
    /// </summary>
    public GridColumn<T, object?> Column(string title, Func<T, object?> content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(content);
        return Add(new GridColumn<T, object?>(this, KeyOf(title), title, null, content));
    }

    /// <summary>Adds one column with a switch for each of several bool fields, which saves when it turns.</summary>
    public GridColumn<T, object?> SwitchGroup(string title, params Expression<Func<T, bool>>[] fields)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        var edits = fields.Select(f => ValuePath<T>.Of(_entity, f))
            .Select(p => p.IsOwn
                ? new EditField(p.Property!, p.Title())
                : throw new InvalidOperationException($"The SwitchGroup \"{title}\" can only change bool columns of the row itself."))
            .ToList();
        if (edits.Count == 0)
        {
            throw new InvalidOperationException($"The SwitchGroup \"{title}\" names no fields.");
        }

        return Add(new GridColumn<T, object?>(this, KeyOf(title), title, null, TurnedOn)).EditSwitches(edits);

        object? TurnedOn(T row) => string.Join(", ", edits.Where(e => e.Property.PropertyInfo?.GetValue(row) is true).Select(e => e.Label));
    }

    /// <summary>Loads a relationship that a function of the list reads, such as <c>p => p.Orders</c> or <c>p => p.Orders.Select(o => o.Customer)</c>.</summary>
    public Grid<T> Include(Expression<Func<T, object?>> relationship)
    {
        ArgumentNullException.ThrowIfNull(relationship);
        var found = IncludeFinder.Find(_entity, relationship);
        if (found.Count == 0)
        {
            throw new InvalidOperationException($"\"{relationship.Body}\" is not a relationship of {typeof(T).Name}.");
        }

        Load(found);
        return this;
    }

    /// <summary>
    /// Changes the query behind the list and its exports. Rows that it leaves out can't be changed, moved, deleted or used by an action either.
    /// </summary>
    public Grid<T> Query(Func<IQueryable<T>, IQueryable<T>> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        Queries.Add((rows, _) => query(rows));
        return this;
    }

    /// <summary>
    /// Changes the query behind the list, for a query that depends on the admin or the request. Rows that it leaves out can't be
    /// changed, moved, deleted or used by an action either.
    /// </summary>
    public Grid<T> Query(Func<IQueryable<T>, PanelContext, IQueryable<T>> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        Queries.Add(query);
        return this;
    }

    /// <summary>The order until the admin clicks a heading. The default is the highest key first. Call it again for a second field.</summary>
    public Grid<T> OrderBy<TKey>(Expression<Func<T, TKey>> by)
    {
        ArgumentNullException.ThrowIfNull(by);
        Orders.Add((by, false));
        return this;
    }

    /// <summary>The order until the admin clicks a heading, from the highest to the lowest.</summary>
    public Grid<T> OrderByDescending<TKey>(Expression<Func<T, TKey>> by)
    {
        ArgumentNullException.ThrowIfNull(by);
        Orders.Add((by, true));
        return this;
    }

    /// <summary>
    /// Lets the admin drag the rows into an order, or move a row with the arrow keys, and save it. The field is a whole number, such as
    /// <c>Position</c>. The list sorts by it until the admin sorts by a column.
    /// </summary>
    public Grid<T> Sortable<TNumber>(Expression<Func<T, TNumber>> field)
        where TNumber : struct, IBinaryInteger<TNumber>
    {
        ArgumentNullException.ThrowIfNull(field);
        var path = ValuePath<T>.Of(_entity, field);
        if (!path.IsOwn || path.Property!.IsPrimaryKey())
        {
            throw new InvalidOperationException($"\"{field.Body}\" can't hold the order of the rows: it must be a whole-number column of {typeof(T).Name}, and not its key.");
        }

        OrderField = path;
        return this;
    }

    /// <summary>Rows on a page. The default is 20.</summary>
    /// <param name="rows">Until the admin picks another number.</param>
    /// <param name="choices">The numbers to choose from. The default is 10, 20, 30, 50 and 100.</param>
    public Grid<T> PerPage(int rows, params int[] choices)
    {
        var all = (choices.Length > 0 ? choices : SizeChoices).Append(rows).Distinct().Order().ToList();
        if (all[0] < 1 || all[^1] > RowKeys<T>.Most)
        {
            throw new InvalidOperationException($"A page has 1 to {RowKeys<T>.Most} rows.");
        }

        RowsPerPage = rows;
        SizeChoices = all;
        return this;
    }

    /// <summary>Shows the rows on one page, up to 1000.</summary>
    public Grid<T> DisablePagination()
    {
        HasPages = false;
        return this;
    }

    /// <summary>Adds filters and tabs.</summary>
    public Grid<T> Filter(Action<GridFilter<T>> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        build(Filters);
        return this;
    }

    /// <summary>Content above the list. The function gets the rows that the search and the filters leave, of all pages.</summary>
    public Grid<T> Header(Func<IQueryable<T>, PanelContext, Task<object?>> content)
    {
        HeaderContent = content;
        return this;
    }

    /// <summary>Content below the list. The function gets the rows that the search and the filters leave, of all pages.</summary>
    public Grid<T> Footer(Func<IQueryable<T>, PanelContext, Task<object?>> content)
    {
        FooterContent = content;
        return this;
    }

    /// <summary>The page behind the New button. It shows to admins who may open it.</summary>
    public Grid<T> CreateUrl(string url)
    {
        NewUrl = url;
        return this;
    }

    /// <summary>The page behind the Edit button of a row. It shows to admins who may open it.</summary>
    public Grid<T> EditUrl(Func<T, string?> url)
    {
        RowEditUrl = url;
        return this;
    }

    /// <summary>
    /// The page behind the View button of a row, in place of the detail page of the panel. It shows to admins who may open it.
    /// </summary>
    public Grid<T> ShowUrl(Func<T, string?> url)
    {
        RowShowUrl = url;
        return this;
    }

    /// <summary>
    /// Adds a button to each row:
    /// <code>
    /// grid.RowAction("publish", "Publish", async (post, context) =>
    /// {
    ///     post.Published = true;
    ///     await context.Get&lt;BlogDbContext&gt;().SaveChangesAsync();
    ///     return PanelResult.Success("Published.");
    /// }).When(post => !post.Published);
    /// </code>
    /// </summary>
    /// <param name="key">Names the action in its URL, such as <c>POST /admin/posts/actions/publish</c>, so permissions can allow it.</param>
    /// <param name="title">The text of the button.</param>
    /// <param name="run">Runs on the server for the row.</param>
    public PanelAction<T, NoInput> RowAction(string key, string title, Func<T, PanelContext, Task<PanelResult>> run) =>
        Add(new PanelAction<T, NoInput>(key, title, ActionFor.Row, (rows, _, context) => run(rows[0], context)));

    /// <summary>Adds a button to each row that asks for input first. See <see cref="PanelAction{T, TInput}"/>.</summary>
    public PanelAction<T, TInput> RowAction<TInput>(string key, string title, Func<T, TInput, PanelContext, Task<PanelResult>> run)
        where TInput : class, new() =>
        Add(new PanelAction<T, TInput>(key, title, ActionFor.Row, (rows, input, context) => run(rows[0], input, context)));

    /// <summary>Adds a button for the checked rows.</summary>
    public PanelAction<T, NoInput> BatchAction(string key, string title, Func<IReadOnlyList<T>, PanelContext, Task<PanelResult>> run) =>
        Add(new PanelAction<T, NoInput>(key, title, ActionFor.Batch, (rows, _, context) => run(rows, context)));

    /// <summary>Adds a button for the checked rows that asks for input first.</summary>
    public PanelAction<T, TInput> BatchAction<TInput>(string key, string title, Func<IReadOnlyList<T>, TInput, PanelContext, Task<PanelResult>> run)
        where TInput : class, new() =>
        Add(new PanelAction<T, TInput>(key, title, ActionFor.Batch, run));

    /// <summary>Adds a button above the list, for no row in particular, such as an import.</summary>
    public PanelAction<T, NoInput> GridAction(string key, string title, Func<PanelContext, Task<PanelResult>> run) =>
        Add(new PanelAction<T, NoInput>(key, title, ActionFor.Grid, (_, _, context) => run(context)));

    /// <summary>Adds a button above the list that asks for input first.</summary>
    public PanelAction<T, TInput> GridAction<TInput>(string key, string title, Func<TInput, PanelContext, Task<PanelResult>> run)
        where TInput : class, new() =>
        Add(new PanelAction<T, TInput>(key, title, ActionFor.Grid, (_, input, context) => run(input, context)));

    /// <summary>Keeps the headings in view while the list scrolls.</summary>
    public Grid<T> FixHeader()
    {
        HasFixedHeader = true;
        return this;
    }

    /// <summary>Keeps the first and the last columns in view while the list scrolls sideways. The buttons count as the last column.</summary>
    public Grid<T> FixColumns(int first, int last = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(first);
        ArgumentOutOfRangeException.ThrowIfNegative(last);
        FixedColumns = (first, last);
        return this;
    }

    /// <summary>A double click on a row opens its edit page, or its view page.</summary>
    public Grid<T> DoubleClick()
    {
        OpensOnDoubleClick = true;
        return this;
    }

    /// <summary>Turns on keys: <c>s</c> search, <c>f</c> filters, <c>c</c> new row, <c>r</c> load again, and the left and right arrows for the pages.</summary>
    public Grid<T> HotKeys()
    {
        HasHotKeys = true;
        return this;
    }

    /// <summary>Leaves out the menu that chooses the columns.</summary>
    public Grid<T> HideColumnSelector()
    {
        HasColumnMenu = false;
        return this;
    }

    /// <summary>Leaves out the CSV and Excel export, and its URL.</summary>
    public Grid<T> DisableExport()
    {
        CanExport = false;
        return this;
    }

    /// <summary>Leaves out the delete buttons, and their URL.</summary>
    public Grid<T> DisableDelete()
    {
        CanDelete = false;
        return this;
    }

    /// <summary>Adds the default columns, and checks what only shows once the list is complete.</summary>
    internal void Complete()
    {
        if (Columns.Count == 0)
        {
            AddDefaultColumns();
        }

        Filters.Check();
        if (Actions.GroupBy(a => a.Key).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw new InvalidOperationException($"Two actions have the key \"{twice.Key}\".");
        }

        if (!Keys.Exist)
        {
            CanDelete = false;
            if (OrderField is not null || Columns.Any(c => c.Edit != CellEdit.None) || Actions.Any(a => a.Scope != ActionFor.Grid))
            {
                throw new InvalidOperationException($"{typeof(T).Name} has no primary key in a property, so its rows can't be changed, moved or used by an action.");
            }
        }
    }

    private void AddDefaultColumns()
    {
        var add = typeof(Grid<T>).GetMethod(nameof(AddDefaultColumn), BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (var property in _entity.GetProperties().Where(p => p.PropertyInfo is not null && p.ClrType != typeof(byte[]) && !SecretName.IsMatch(p.Name)))
        {
            var row = Expression.Parameter(typeof(T), "row");
            add.MakeGenericMethod(property.PropertyInfo!.PropertyType)
                .Invoke(this, new object[] { Expression.Lambda(Expression.Property(row, property.PropertyInfo), row) });
        }
    }

    private void AddDefaultColumn<TValue>(Expression<Func<T, TValue>> value)
    {
        var column = Column(value);
        if (ListEditor.ItemOf(typeof(TValue)) is null)
        {
            column.Sortable();
        }

        if (typeof(TValue) == typeof(string))
        {
            column.Searchable().Limit(60);
        }
    }

    private TColumn Add<TColumn>(TColumn column)
        where TColumn : GridColumn<T>
    {
        Columns.Add(column);
        return column;
    }

    private PanelAction<T, TInput> Add<TInput>(PanelAction<T, TInput> action)
        where TInput : class, new()
    {
        Actions.Add(action);
        return action;
    }

    private void Load(IEnumerable<string> relationships) => Includes.AddRange(relationships.Where(r => !Includes.Contains(r)).ToList());

    private string KeyOf(string name)
    {
        var plain = Regex.Replace(name, "[^A-Za-z0-9.]+", "-").Trim('-');
        plain = plain.Length == 0 ? "column-" + (Columns.Count + 1) : plain;
        var key = plain;
        for (var i = 2; Columns.Any(c => c.Key == key); i++)
        {
            key = plain + "-" + i;
        }

        return key;
    }
}
