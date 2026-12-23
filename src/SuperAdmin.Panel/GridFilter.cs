using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;
using SuperAdmin.Panel.Internal;

namespace SuperAdmin.Panel;

/// <summary>
/// The filters of a list. Each method takes the field and, optionally, the label of its input:
/// <code>
/// grid.Filter(filter =>
/// {
///     filter.Like(p => p.Title);
///     filter.Between(p => p.CreatedAt, "Created");
///     filter.In(p => p.Status);
///     filter.Tab("live", "Live", posts => posts.Where(p => p.Published));
/// });
/// </code>
/// A field may be one of a relationship, such as <c>p => p.Category!.Name</c>. Days are as the database stores them.
/// </summary>
public sealed class GridFilter<T>
    where T : class
{
    private readonly IEntityType _entity;

    internal GridFilter(IEntityType entity) => _entity = entity;

    internal List<GridFilterInput<T>> Inputs { get; } = new();

    internal List<(string Key, string Label, Func<IQueryable<T>, IQueryable<T>> Query)> Tabs { get; } = new();

    /// <summary>The text contains what the admin enters. Upper and lower case are the same.</summary>
    public GridFilterInput<T, string?> Like(Expression<Func<T, string?>> field, string? label = null) => Add(FilterKind.Like, field, label);

    /// <summary>The text starts with what the admin enters.</summary>
    public GridFilterInput<T, string?> StartsWith(Expression<Func<T, string?>> field, string? label = null) => Add(FilterKind.StartsWith, field, label);

    /// <summary>The text ends with what the admin enters.</summary>
    public GridFilterInput<T, string?> EndsWith(Expression<Func<T, string?>> field, string? label = null) => Add(FilterKind.EndsWith, field, label);

    /// <summary>The field has the value. A date and time matches the whole day. An enum and a bool offer their values.</summary>
    public GridFilterInput<T, TValue> Equal<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FilterKind.Equal, field, label);

    /// <summary>The field has another value, or none.</summary>
    public GridFilterInput<T, TValue> NotEqual<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FilterKind.NotEqual, field, label);

    /// <summary>The field has one of the checked values. An enum offers its values; another type needs <c>Options</c>.</summary>
    public GridFilterInput<T, TValue> In<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FilterKind.In, field, label);

    /// <summary>The field has none of the checked values.</summary>
    public GridFilterInput<T, TValue> NotIn<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FilterKind.NotIn, field, label);

    /// <summary>The number or date lies from one value up to and including another. Either may be empty.</summary>
    public GridFilterInput<T, TValue> Between<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FilterKind.Between, field, label);

    /// <summary>The number is above the value, or the date after the day.</summary>
    public GridFilterInput<T, TValue> Above<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FilterKind.Above, field, label);

    /// <summary>The number is below the value, or the date before the day.</summary>
    public GridFilterInput<T, TValue> Below<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FilterKind.Below, field, label);

    /// <summary>The date is on this day of a month, from 1 to 31.</summary>
    public GridFilterInput<T, TValue> Day<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FilterKind.Day, field, label);

    /// <summary>The date is in this month of any year, from 1 to 12.</summary>
    public GridFilterInput<T, TValue> Month<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FilterKind.Month, field, label);

    /// <summary>The date is in this year.</summary>
    public GridFilterInput<T, TValue> Year<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FilterKind.Year, field, label);

    /// <summary>The time is at this hour and minute, on any day.</summary>
    public GridFilterInput<T, TValue> Time<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FilterKind.Time, field, label);

    /// <summary>The admin chooses how to compare: is, is not, is above, is below, contains, starts with or ends with, as fits the field.</summary>
    public GridFilterInput<T, TValue> Group<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FilterKind.Group, field, label);

    /// <summary>
    /// A query of your own with the text that the admin enters:
    /// <code>filter.Where("tag", "Tag", (posts, tag) => posts.Where(p => p.Tags.Any(t => t.Name == tag)));</code>
    /// </summary>
    /// <param name="key">Its name in the URL.</param>
    /// <param name="label">The label of its input.</param>
    /// <param name="query">Gets the rows and the text.</param>
    public GridFilterInput<T, string?> Where(string key, string label, Func<IQueryable<T>, string, IQueryable<T>> query)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(query);
        return Add(new GridFilterInput<T, string?>(FilterKind.Where, key, label, null) { Query = query });
    }

    /// <summary>A tab above the list that shows only the rows of a query.</summary>
    /// <param name="key">Its name in the URL.</param>
    /// <param name="label">The text of the tab.</param>
    /// <param name="query">Picks its rows.</param>
    public void Tab(string key, string label, Func<IQueryable<T>, IQueryable<T>> query)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(query);
        if (Tabs.Any(t => t.Key == key))
        {
            throw new InvalidOperationException($"Two tabs have the key \"{key}\".");
        }

        Tabs.Add((key, label, query));
    }

    private GridFilterInput<T, TValue> Add<TValue>(FilterKind kind, LambdaExpression field, string? label)
    {
        var path = ValuePath<T>.Of(_entity, field);
        if (path.Property is null)
        {
            throw new InvalidOperationException($"The filter {kind} of \"{field.Body}\" needs a field that is a column of the database. Use Where for anything else.");
        }

        return Add(new GridFilterInput<T, TValue>(kind, path.Path!, label ?? path.Title(), path));
    }

    private GridFilterInput<T, TValue> Add<TValue>(FilterKind kind, Expression<Func<T, TValue>> field, string? label) => Add<TValue>(kind, (LambdaExpression)field, label);

    private GridFilterInput<T, TValue> Add<TValue>(GridFilterInput<T, TValue> input)
    {
        if (Inputs.Any(i => i.Key == input.Key))
        {
            throw new InvalidOperationException($"Two filters are for \"{input.Key}\". Group or Where can do the work of both.");
        }

        input.CheckType();
        Inputs.Add(input);
        return input;
    }

    internal void Check()
    {
        foreach (var input in Inputs)
        {
            input.Check();
        }
    }
}

/// <summary>One filter of a list.</summary>
public abstract class GridFilterInput<T>
    where T : class
{
    private protected GridFilterInput(FilterKind kind, string key, string label, ValuePath<T>? path)
    {
        Kind = kind;
        Key = key;
        Label = label;
        Path = path;
    }

    internal FilterKind Kind { get; }

    internal string Key { get; }

    internal string Label { get; }

    internal ValuePath<T>? Path { get; }

    internal Func<IQueryable<T>, string, IQueryable<T>>? Query { get; init; }

    internal OptionList? Choices { get; private protected set; }

    internal string? HelpText { get; private protected set; }

    internal bool IsHidden { get; private protected set; }

    internal bool IsSelector { get; private protected set; }

    /// <summary>The key of the column whose heading holds the filter, or null for the panel.</summary>
    internal string? Heading { get; set; }

    internal Type Type => Path?.Expression.ReturnType ?? typeof(string);

    internal void CheckType()
    {
        var type = Nullable.GetUnderlyingType(Type) ?? Type;
        var fits = Kind switch
        {
            FilterKind.Between or FilterKind.Above or FilterKind.Below => ValueText.IsNumber(type) || ValueText.IsDate(type),
            FilterKind.Day or FilterKind.Month or FilterKind.Year => ValueText.IsDate(type),
            FilterKind.Time => type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeOnly),
            _ => type == typeof(string) || type.IsValueType,
        };
        if (!fits)
        {
            throw new InvalidOperationException($"The filter {Kind} does not fit \"{Key}\", which is a {type.Name}.");
        }
    }

    internal void Check()
    {
        if (Kind is FilterKind.In or FilterKind.NotIn && Choices is null)
        {
            throw new InvalidOperationException($"The filter {Kind} of \"{Key}\" needs Options.");
        }

        if (IsSelector && (Choices is null || Kind is not (FilterKind.In or FilterKind.Equal) || IsHidden || Heading is not null))
        {
            throw new InvalidOperationException($"The Selector of \"{Key}\" needs an In or Equal filter with Options, in the panel.");
        }
    }
}

/// <inheritdoc cref="GridFilterInput{T}"/>
public sealed class GridFilterInput<T, TValue> : GridFilterInput<T>
    where T : class
{
    internal GridFilterInput(FilterKind kind, string key, string label, ValuePath<T>? path)
        : base(kind, key, label, path)
    {
        if (kind is FilterKind.Equal or FilterKind.NotEqual or FilterKind.In or FilterKind.NotIn)
        {
            Choices = OptionList.Of(typeof(TValue));
        }
    }

    /// <summary>The values that the admin chooses from.</summary>
    public GridFilterInput<T, TValue> Options(params (TValue Value, string Label)[] options)
    {
        Choices = OptionList.Of(options);
        return this;
    }

    /// <summary>
    /// Loads the values for each request:
    /// <code>filter.In(p => p.CategoryId, "Category").Options(c => c.Get&lt;ShopDbContext&gt;().Categories.Select(x => new PanelOption(x.Id, x.Name)));</code>
    /// </summary>
    public GridFilterInput<T, TValue> Options(Func<PanelContext, IQueryable<PanelOption>> options)
    {
        Choices = OptionList.Of(options);
        return this;
    }

    /// <summary>A line of text below the input.</summary>
    public GridFilterInput<T, TValue> Help(string text)
    {
        HelpText = text;
        return this;
    }

    /// <summary>Leaves the filter out of the panel. A link can still filter the list with it, such as <c>?f.Status=Draft</c>.</summary>
    public GridFilterInput<T, TValue> Hidden()
    {
        IsHidden = true;
        return this;
    }

    /// <summary>Shows the options as a row of choices above the list, which filter at once. For In, which picks several, and Equal, which picks one.</summary>
    public GridFilterInput<T, TValue> Selector()
    {
        IsSelector = true;
        return this;
    }
}
