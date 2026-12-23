using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Metadata;
using SuperAdmin.Panel.Internal;

namespace SuperAdmin.Panel;

/// <summary>
/// The detail page of a row, at <c>/admin/posts/{id}</c>: its fields, the rows of its relationships and content of your own.
/// <code>
/// protected override void Show(Show&lt;Post&gt; show)
/// {
///     show.Title(p => p.Title);
///     show.Field(p => p.Title);
///     show.Field(p => p.Cover).Image();
///     show.Divider();
///     show.Field(p => p.Status).Label();
///     show.One(p => p.Author, "Author", author => { author.Field(a => a.Name); author.Field(a => a.Email); });
///     show.Many(p => p.Comments, "Comments", comments => { comments.Column(c => c.Text).Limit(80); comments.PerPage(5); });
/// }
/// </code>
/// Fields take the options of a list column, such as <c>Label</c>, <c>Image</c>, <c>Format</c> or <c>Link</c>. A mistake stops the
/// application when it starts, with a message.
/// </summary>
public sealed class Show<T>
    where T : class
{
    private readonly IEntityType _entity;
    private readonly bool _isNested;

    internal Show(IEntityType entity, bool isNested = false)
    {
        _entity = entity;
        _isNested = isNested;
        Fields = new Grid<T>(entity);
    }

    /// <summary>The fields, as the columns of a grid that is never shown, so they render as the cells of a list.</summary>
    internal Grid<T> Fields { get; }

    /// <summary>The fields, lines and panels in their order. A field is its column; a line is null.</summary>
    internal List<object?> Items { get; } = new();

    internal Func<T, string?>? Heading { get; private set; }

    internal List<(string Label, string Icon, Func<T, string?> Url)> Tools { get; } = new();

    internal bool CanList { get; private set; } = true;

    internal bool CanEdit { get; private set; } = true;

    internal bool CanDelete { get; private set; } = true;

    internal IEnumerable<GridColumn<T>> FieldColumns => Items.OfType<GridColumn<T>>();

    internal IEnumerable<IShowPart<T>> Parts => Items.OfType<IShowPart<T>>();

    /// <summary>Adds a field: a field of the row, a field of a relationship such as <c>p => p.Author!.Name</c>, or any expression of the row.</summary>
    public GridColumn<T, TValue> Field<TValue>(Expression<Func<T, TValue>> value, string? title = null)
    {
        var column = Fields.Column(value, title);
        Items.Add(column);
        return column;
    }

    /// <summary>Adds a field with content of your own: text, which is escaped, or an <c>IHtmlContent</c>, which is not.</summary>
    public GridColumn<T, object?> Field(string title, Func<T, object?> content)
    {
        var column = Fields.Column(title, content);
        Items.Add(column);
        return column;
    }

    /// <summary>A line between two fields.</summary>
    public Show<T> Divider()
    {
        Items.Add(null);
        return this;
    }

    /// <summary>The heading of the page. The default is "Details".</summary>
    public Show<T> Title(Func<T, string?> title)
    {
        Heading = title ?? throw new ArgumentNullException(nameof(title));
        return this;
    }

    /// <summary>Loads a relationship that a function of the page reads, such as <c>p => p.Author</c>.</summary>
    public Show<T> Include(Expression<Func<T, object?>> relationship)
    {
        Fields.Include(relationship);
        return this;
    }

    /// <summary>
    /// A panel with the one row of a relationship, such as <c>p => p.Author</c>. It says "None." when there is no row. When the other
    /// entity has a resource, the panel has a View button to its page.
    /// </summary>
    public Show<T> One<TRelated>(Expression<Func<T, TRelated?>> relationship, string? title, Action<Show<TRelated>> build)
        where TRelated : class
    {
        Outer(nameof(One));
        ArgumentNullException.ThrowIfNull(build);
        var member = Member(relationship, nameof(One));
        if (_entity.FindNavigation(member.Name) is not { IsCollection: false } navigation)
        {
            throw new InvalidOperationException($"One(\"{member.Name}\") needs a relationship of {typeof(T).Name} to one row.");
        }

        var inner = new Show<TRelated>(navigation.TargetEntityType, isNested: true);
        build(inner);
        if (!inner.FieldColumns.Any())
        {
            throw new InvalidOperationException($"One(\"{member.Name}\") shows no fields. Add some with Field.");
        }

        inner.Check();
        Load(member.Name);
        foreach (var path in inner.Fields.Includes)
        {
            Load(member.Name + "." + path);
        }

        Items.Add(new OneShowPart<T, TRelated>(title ?? ValueText.TitleOf(member), member, navigation.TargetEntityType, inner));
        return this;
    }

    /// <summary>
    /// A table of the rows of a relationship, such as <c>p => p.Comments</c> or a many-to-many one. Describe it like a list: its columns,
    /// <c>Sortable</c>, <c>PerPage</c> and <c>Query</c>. It has its own page links and order, but no search, filters or export.
    /// </summary>
    public Show<T> Many<TChild>(Expression<Func<T, IEnumerable<TChild>>> relationship, string? title, Action<Grid<TChild>> build)
        where TChild : class
    {
        Outer(nameof(Many));
        ArgumentNullException.ThrowIfNull(build);
        var member = Member(relationship, nameof(Many));
        var target = _entity.FindNavigation(member.Name) is { IsCollection: true } navigation ? navigation.TargetEntityType
            : _entity.FindSkipNavigation(member.Name)?.TargetEntityType
              ?? throw new InvalidOperationException($"Many(\"{member.Name}\") needs a relationship of {typeof(T).Name} to several rows.");
        var grid = new Grid<TChild>(target);
        build(grid);
        grid.Complete();
        if (grid.Columns.Any(c => c.Edit != CellEdit.None) || grid.Actions.Count > 0 || grid.OrderField is not null || grid.Filters.Inputs.Count > 0 || grid.Filters.Tabs.Count > 0)
        {
            throw new InvalidOperationException($"Many(\"{member.Name}\") is a table of a detail page: it can't change values, run actions, order rows or filter them.");
        }

        if (!new RowKeys<TChild>(target).Exist)
        {
            throw new InvalidOperationException($"Many(\"{member.Name}\"): {typeof(TChild).Name} has no primary key in a property, so its rows can't be listed in pages.");
        }

        var key = member.Name.ToLowerInvariant();
        Items.Add(new ManyShowPart<T, TChild>(title ?? ValueText.TitleOf(member), key, relationship, new RowKeys<T>(_entity), target, grid));
        return this;
    }

    /// <summary>A widget below the fields, made for the row. Return null to add nothing.</summary>
    public Show<T> Content(Func<T, PanelContext, Task<PanelWidget?>> content)
    {
        Outer(nameof(Content));
        Items.Add(new ContentShowPart<T>(content ?? throw new ArgumentNullException(nameof(content))));
        return this;
    }

    /// <summary>A button beside the title that opens the URL that the function returns. An empty URL gives no button.</summary>
    /// <param name="label">The text of the button.</param>
    /// <param name="icon">An icon class, such as <c>icon-external-link-alt</c>.</param>
    /// <param name="url">The URL for the row. One that starts with <c>/</c> is inside the application.</param>
    public Show<T> Tool(string label, string icon, Func<T, string?> url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        Tools.Add((label, icon ?? "", url ?? throw new ArgumentNullException(nameof(url))));
        return this;
    }

    /// <summary>Hides the button back to the list.</summary>
    public Show<T> DisableList()
    {
        CanList = false;
        return this;
    }

    /// <summary>Hides the Edit button. The edit page still opens at its URL: use permissions to prevent changes.</summary>
    public Show<T> DisableEdit()
    {
        CanEdit = false;
        return this;
    }

    /// <summary>Hides the Delete button. Use permissions to prevent deleting.</summary>
    public Show<T> DisableDelete()
    {
        CanDelete = false;
        return this;
    }

    /// <summary>Refuses the options of a list column, which a detail page does not have.</summary>
    internal void Check()
    {
        foreach (var column in FieldColumns)
        {
            var option = column.SortExpression is not null ? "Sortable" : column.IsSearchable ? "Searchable" : column.Edit != CellEdit.None ? "Editable"
                : column.HeadingFilter is not null ? "Filter" : column.HasTotal ? "TotalRow" : column.IsHidden ? "Hide" : null;
            if (option is not null)
            {
                throw new InvalidOperationException($"The field \"{column.Title}\" has {option}, an option of the list that a detail page doesn't have.");
            }
        }
    }

    /// <summary>The page of a resource without <c>Show</c>: the columns of the list, then the inputs of the form that the list doesn't have.</summary>
    internal void Default(Grid<T> grid, Form<T>? form)
    {
        Items.AddRange(grid.Columns);
        Fields.Includes.AddRange(grid.Includes.Where(i => !Fields.Includes.Contains(i)));
        if (form is null)
        {
            return;
        }

        var shown = grid.Columns.Select(c => c.Path?.Path).Where(p => p is not null).ToHashSet();
        var add = typeof(Show<T>).GetMethod(nameof(DefaultField), BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (var item in form.All)
        {
            if (item.Input == FormInput.Display && item.Shown is { } read)
            {
                Items.Add(Fields.Column(item.Label, read));
            }
            else if (item.Member is { } member && item.Property is not null && !item.IsLayout && item.Related is null && item.Nested is null
                     && item.Input is not (FormInput.Password or FormInput.Hidden) && !shown.Contains(member.Name))
            {
                shown.Add(member.Name);
                var row = Expression.Parameter(typeof(T), "row");
                var field = (GridColumn<T>)add.MakeGenericMethod(member.PropertyType).Invoke(this, new object[] { Expression.Lambda(Expression.Property(row, member), row), item.Label })!;
                if (item.Input is FormInput.Image or FormInput.MultipleImage)
                {
                    field.ShowAsImage();
                }
            }
        }
    }

    private GridColumn<T> DefaultField<TValue>(Expression<Func<T, TValue>> value, string title) => Field(value, title);

    private void Load(string path)
    {
        if (!Fields.Includes.Contains(path))
        {
            Fields.Includes.Add(path);
        }
    }

    private void Outer(string option)
    {
        if (_isNested)
        {
            throw new InvalidOperationException($"{option} can't be inside a One panel. A panel shows fields only.");
        }
    }

    private static PropertyInfo Member(LambdaExpression expression, string option) =>
        expression?.Body is MemberExpression { Member: PropertyInfo property } member && member.Expression == expression.Parameters[0]
            ? property
            : throw new InvalidOperationException($"{option} needs a property of {typeof(T).Name}, such as p => p.Author.");
}
