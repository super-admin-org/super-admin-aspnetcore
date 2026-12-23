using System.Collections;
using System.Linq.Expressions;
using Microsoft.AspNetCore.Html;
using Microsoft.EntityFrameworkCore.Metadata;
using SuperAdmin.Panel.Internal;

namespace SuperAdmin.Panel;

internal enum CellLook
{
    Auto,
    Label,
    Image,
    File,
    Download,
    Table,
    Json,
    Html,
    Progress,
    FileSize,
}

internal enum CellEdit
{
    None,
    Text,
    Textarea,
    Switch,
    Select,
    Radio,
    Checkbox,
    Order,
}

/// <summary>A field that a cell can change.</summary>
internal sealed record EditField(IProperty Property, string Label);

/// <summary>One column of a list. <c>grid.Column(...)</c> adds it.</summary>
public abstract class GridColumn<T>
    where T : class
{
    private protected GridColumn(Grid<T> grid, string key, string title, ValuePath<T>? path, Func<T, object?> read)
    {
        Grid = grid;
        Key = key;
        Title = title;
        Path = path;
        Read = read;
    }

    private protected Grid<T> Grid { get; }

    /// <summary>Its name in the URL and in the page.</summary>
    internal string Key { get; }

    internal string Title { get; }

    internal ValuePath<T>? Path { get; }

    internal Func<T, object?> Read { get; }

    internal LambdaExpression? SortExpression { get; private protected set; }

    internal bool IsSearchable { get; private protected set; }

    internal bool IsHidden { get; private protected set; }

    internal string? HelpText { get; private protected set; }

    internal GridFilterInput<T>? HeadingFilter { get; private protected set; }

    internal bool HasTotal { get; private protected set; }

    internal Func<decimal, object?>? TotalFormat { get; private protected set; }

    internal CellLook Look { get; private protected set; }

    internal Func<T, object?, string?>? LabelColor { get; private protected set; }

    internal Func<T, object?>? Content { get; private protected set; }

    internal Func<object?, string?>? Words { get; private protected set; }

    internal string? TextFormat { get; private protected set; }

    internal int? MostCharacters { get; private protected set; }

    internal Func<T, string?>? Href { get; private protected set; }

    internal string? Before { get; private protected set; }

    internal string? After { get; private protected set; }

    internal decimal FullAt { get; private protected set; } = 100;

    internal string? Folder { get; private protected set; }

    internal bool IsCopyable { get; private protected set; }

    internal bool IsSecret { get; private protected set; }

    internal bool HasQrCode { get; private protected set; }

    internal Func<T, object?>? ExpandContent { get; private protected set; }

    internal (string Title, Func<T, object?> Content)? Dialog { get; private protected set; }

    internal CellEdit Edit { get; private protected set; }

    internal IReadOnlyList<EditField> EditFields { get; private protected set; } = Array.Empty<EditField>();

    internal OptionList? EditOptions { get; private protected set; }

    internal Func<T, object?, string?>? Check { get; private protected set; }

    /// <summary>Shows the value as a picture, for the field of an image input on a detail page without <c>Show</c>.</summary>
    internal void ShowAsImage() => Look = CellLook.Image;

    /// <summary>A plain number, which lines up at the right.</summary>
    internal bool IsNumber => Path is not null && ValueText.IsNumber(Path.Expression.ReturnType) && Path.Member?.Name.EndsWith("Id", StringComparison.Ordinal) != true
                              && Words is null && Content is null && Look is CellLook.Auto or CellLook.FileSize && EditOptions is null && Edit != CellEdit.Order;

    /// <summary>The condition that the column holds the searched text, or null when it can't, such as a word for a number.</summary>
    internal Expression? SearchCondition(ParameterExpression row, string text)
    {
        var field = Rebind.Body(Path!.Expression, row);
        return field.Type == typeof(string)
            ? Conditions.Contains(field, text)
            : ValueText.TryParse(field.Type, text, out var value, out _) && value is not null
                ? Expression.Equal(field, Conditions.Value(value, field.Type))
                : null;
    }
}

/// <summary>One column of a list, with values of the type <typeparamref name="TValue"/>.</summary>
public sealed class GridColumn<T, TValue> : GridColumn<T>
    where T : class
{
    internal GridColumn(Grid<T> grid, string key, string title, ValuePath<T>? path, Func<T, object?> read)
        : base(grid, key, title, path, read)
    {
    }

    /// <summary>Makes the heading a link that sorts the list. A field of a relationship works too.</summary>
    public GridColumn<T, TValue> Sortable()
    {
        SortExpression = DatabaseField(nameof(Sortable), "Use SortBy to sort by another field.").Expression;
        return this;
    }

    /// <summary>Sorts the list by another field or expression that the database can read, for a column that shows something else.</summary>
    public GridColumn<T, TValue> SortBy<TKey>(Expression<Func<T, TKey>> by)
    {
        SortExpression = by ?? throw new ArgumentNullException(nameof(by));
        return this;
    }

    /// <summary>Adds the column to the search box: part of a text, or the same whole number or UUID.</summary>
    public GridColumn<T, TValue> Searchable()
    {
        var type = DatabaseField(nameof(Searchable), "A filter with Where can search anything else.").Expression.ReturnType;
        if (type != typeof(string) && !ValueText.IsWhole(type) && (Nullable.GetUnderlyingType(type) ?? type) != typeof(Guid))
        {
            throw Wrong("can't be searched: only a text, a whole number and a UUID can. Give it a filter.");
        }

        IsSearchable = true;
        return this;
    }

    /// <summary>Shows what the function returns in place of the value: text, which is escaped, or an <see cref="IHtmlContent"/>, which is not.</summary>
    public GridColumn<T, TValue> Display(Func<T, object?> content)
    {
        Content = content ?? throw new ArgumentNullException(nameof(content));
        return this;
    }

    /// <summary>A .NET format, such as <c>N2</c> for a number or <c>d MMM yyyy</c> for a date, in the culture of the request.</summary>
    public GridColumn<T, TValue> Format(string format)
    {
        TextFormat = format;
        return this;
    }

    /// <summary>Shows a text for each value, such as "Open" for 1. Other values show as they are.</summary>
    public GridColumn<T, TValue> Using(params (TValue Value, string Text)[] texts)
    {
        Words = value => texts.Where(t => Equals(t.Value, value)).Select(t => t.Text).FirstOrDefault();
        return this;
    }

    /// <summary>Shows the value, or each value of a list, as a grey badge.</summary>
    public GridColumn<T, TValue> Label()
    {
        LabelColor = (_, _) => null;
        return LookLike(CellLook.Label);
    }

    /// <summary>Shows the value as a badge in its colour: primary, secondary, success, info, warning, danger, light or dark.</summary>
    public GridColumn<T, TValue> Label(params (TValue Value, string Color)[] colors)
    {
        LabelColor = (_, value) => colors.Where(c => Equals(c.Value, value)).Select(c => c.Color).FirstOrDefault();
        return LookLike(CellLook.Label);
    }

    /// <summary>Shows the value as a badge in the colour that the function returns for the row.</summary>
    public GridColumn<T, TValue> Label(Func<T, string?> color)
    {
        LabelColor = (row, _) => color(row);
        return LookLike(CellLook.Label);
    }

    /// <summary>Shows a picture, or each picture of a list. A click opens it larger.</summary>
    /// <param name="folder">Where a value without a scheme or a leading <c>/</c> is. The default is <see cref="SuperAdminPanelOptions.FilesUrl"/>.</param>
    public GridColumn<T, TValue> Image(string? folder = null)
    {
        Folder = folder;
        return LookLike(CellLook.Image);
    }

    /// <summary>Shows a link that opens the file, or each file of a list.</summary>
    /// <param name="folder">Where a value without a scheme or a leading <c>/</c> is. The default is <see cref="SuperAdminPanelOptions.FilesUrl"/>.</param>
    public GridColumn<T, TValue> File(string? folder = null)
    {
        Folder = folder;
        return LookLike(CellLook.File);
    }

    /// <summary>Shows a link that downloads the file, or each file of a list.</summary>
    /// <param name="folder">Where a value without a scheme or a leading <c>/</c> is. The default is <see cref="SuperAdminPanelOptions.FilesUrl"/>.</param>
    public GridColumn<T, TValue> Downloadable(string? folder = null)
    {
        Folder = folder;
        return LookLike(CellLook.Download);
    }

    /// <summary>Shows an object, a list of objects, or text that holds their JSON as a small table.</summary>
    public GridColumn<T, TValue> Table() => LookLike(CellLook.Table);

    /// <summary>Shows the value as indented JSON.</summary>
    public GridColumn<T, TValue> Json() => LookLike(CellLook.Json);

    /// <summary>
    /// Shows the text as markup, without escaping it. Only for markup that your application wrote or cleaned: a script in it
    /// runs with the rights of the admin who opens the list.
    /// </summary>
    public GridColumn<T, TValue> Html() => LookLike(CellLook.Html);

    /// <summary>Shows a number of bytes in KB, MB, GB or TB.</summary>
    public GridColumn<T, TValue> FileSize()
    {
        NeedNumber(nameof(FileSize));
        return LookLike(CellLook.FileSize);
    }

    /// <summary>Shows a number as a bar that is full at <paramref name="full"/>.</summary>
    public GridColumn<T, TValue> ProgressBar(decimal full = 100)
    {
        NeedNumber(nameof(ProgressBar));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(full);
        FullAt = full;
        return LookLike(CellLook.Progress);
    }

    /// <summary>Cuts a text after this many characters. The whole text is in the tooltip and in exports.</summary>
    public GridColumn<T, TValue> Limit(int characters)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(characters);
        MostCharacters = characters;
        return this;
    }

    /// <summary>Links the value to the URL that the function returns. A URL that starts with <c>/</c> is inside the application.</summary>
    public GridColumn<T, TValue> Link(Func<T, string?> url)
    {
        Href = url ?? throw new ArgumentNullException(nameof(url));
        return this;
    }

    /// <summary>Text before the value. Exports leave it out.</summary>
    public GridColumn<T, TValue> Prefix(string text)
    {
        Before = text;
        return this;
    }

    /// <summary>Text after the value. Exports leave it out.</summary>
    public GridColumn<T, TValue> Suffix(string text)
    {
        After = text;
        return this;
    }

    /// <summary>Adds a button that copies the value.</summary>
    public GridColumn<T, TValue> Copyable()
    {
        IsCopyable = true;
        return this;
    }

    /// <summary>
    /// Shows dots until the admin clicks them. The value is still in the page and in exports, so it is no protection from the admin.
    /// </summary>
    public GridColumn<T, TValue> Secret()
    {
        IsSecret = true;
        return this;
    }

    /// <summary>Adds a button that opens a QR code of the value.</summary>
    public GridColumn<T, TValue> QrCode()
    {
        HasQrCode = true;
        return this;
    }

    /// <summary>Adds a button that opens the content in a row below: text, or an <see cref="IHtmlContent"/>.</summary>
    public GridColumn<T, TValue> Expand(Func<T, object?> content)
    {
        ExpandContent = content ?? throw new ArgumentNullException(nameof(content));
        return this;
    }

    /// <summary>Adds a button that opens the content in a dialog: text, or an <see cref="IHtmlContent"/>.</summary>
    public GridColumn<T, TValue> Modal(string title, Func<T, object?> content)
    {
        Dialog = (title, content ?? throw new ArgumentNullException(nameof(content)));
        return this;
    }

    /// <summary>Shows a question mark in the heading, which explains the column.</summary>
    public GridColumn<T, TValue> Help(string text)
    {
        HelpText = text;
        return this;
    }

    /// <summary>Leaves the column out until the admin picks it in the column menu.</summary>
    public GridColumn<T, TValue> Hide()
    {
        IsHidden = true;
        return this;
    }

    /// <summary>Shows the sum of the column below the list: of all rows that the search and the filters leave, not only of the page.</summary>
    /// <param name="format">What to show for the sum, such as <c>total => total.ToString("C")</c>.</param>
    public GridColumn<T, TValue> TotalRow(Func<decimal, object?>? format = null)
    {
        DatabaseField(nameof(TotalRow), "The database adds it up.");
        NeedNumber(nameof(TotalRow));
        HasTotal = true;
        TotalFormat = format;
        return this;
    }

    /// <summary>
    /// Puts a filter in the heading. Without an argument it fits the field: contains for a text, the options for an enum and a bool,
    /// a range for a number and a date.
    /// </summary>
    public GridColumn<T, TValue> Filter(Func<GridFilter<T>, GridFilterInput<T>>? filter = null)
    {
        var filters = Grid.Filters;
        if (filter is not null)
        {
            HeadingFilter = filter(filters);
        }
        else
        {
            var path = DatabaseField(nameof(Filter), "Pass a filter that names the field.");
            var type = Nullable.GetUnderlyingType(typeof(TValue)) ?? typeof(TValue);
            HeadingFilter = path.Expression switch
            {
                Expression<Func<T, string?>> text => filters.Like(text, Title),
                Expression<Func<T, TValue>> value when ValueText.IsNumber(type) || ValueText.IsDate(type) => filters.Between(value, Title),
                Expression<Func<T, TValue>> value when type.IsEnum => filters.In(value, Title),
                Expression<Func<T, TValue>> value => filters.Equal(value, Title),
                _ => throw Wrong("has no filter that fits it. Pass one."),
            };
        }

        HeadingFilter.Heading = Key;
        return this;
    }

    /// <summary>
    /// A click on the value opens an input, and Enter saves it. The data annotations of the property and <see cref="Validate"/> check it,
    /// and the resource's hooks run.
    /// </summary>
    public GridColumn<T, TValue> Editable() => EditAs(CellEdit.Text);

    /// <summary>As <see cref="Editable"/>, with a box of several lines.</summary>
    public GridColumn<T, TValue> Textarea() => EditAs(CellEdit.Textarea);

    /// <summary>A switch for a bool, which saves when it turns.</summary>
    public GridColumn<T, TValue> Switch()
    {
        if (typeof(TValue) != typeof(bool))
        {
            throw Wrong("is not a bool, so it has no Switch.");
        }

        return EditAs(CellEdit.Switch);
    }

    /// <summary>A menu that saves when the admin picks another value. An enum and a bool offer their values.</summary>
    public GridColumn<T, TValue> Select(params (TValue Value, string Label)[] options) => EditAs(CellEdit.Select, options);

    /// <summary>A menu whose choices are loaded for each request, such as the categories for a <c>CategoryId</c>.</summary>
    public GridColumn<T, TValue> Select(Func<PanelContext, IQueryable<PanelOption>> options) => EditAs(CellEdit.Select, OptionList.Of(options));

    /// <summary>A click on the value opens a radio button for each choice. An enum and a bool offer their values.</summary>
    public GridColumn<T, TValue> Radio(params (TValue Value, string Label)[] options) => EditAs(CellEdit.Radio, options);

    /// <summary>A click on the value opens a checkbox for each choice, for a field that holds a list, such as a <c>List&lt;string&gt;</c>.</summary>
    public GridColumn<T, TValue> Checkbox(params PanelOption[] options)
    {
        var item = ListEditor.ItemOf(typeof(TValue)) ?? throw Wrong("does not hold a list, so it has no Checkbox.");
        return EditAs(CellEdit.Checkbox, options.Length > 0
            ? OptionList.Of(options.Select(o => (o.Value, o.Label)).ToArray())
            : OptionList.Of(item) ?? throw Wrong("needs the options of its Checkbox."));
    }

    /// <summary>
    /// Arrows that move the row up or down, by swapping its number with that of the row before or after it.
    /// Sort the list by the field: <c>grid.OrderBy(p => p.Position)</c>. <c>grid.Sortable(p => p.Position)</c> lets the admin drag the rows instead.
    /// </summary>
    public GridColumn<T, TValue> Orderable()
    {
        if (!ValueText.IsWhole(typeof(TValue)) || Nullable.GetUnderlyingType(typeof(TValue)) is not null)
        {
            throw Wrong("must be a whole number, and not nullable, to be Orderable.");
        }

        return EditAs(CellEdit.Order);
    }

    /// <summary>Checks a value that the admin enters in the list. Return the message to show, or null when the value is good.</summary>
    public GridColumn<T, TValue> Validate(Func<T, TValue, string?> check)
    {
        ArgumentNullException.ThrowIfNull(check);
        Check = (row, value) => check(row, (TValue)value!);
        return this;
    }

    private GridColumn<T, TValue> EditAs(CellEdit edit, (TValue Value, string Label)[] options) =>
        EditAs(edit, options.Length > 0 ? OptionList.Of(options) : OptionList.Of(typeof(TValue)) ?? throw Wrong($"needs the options of its {edit}."));

    private GridColumn<T, TValue> EditAs(CellEdit edit, OptionList? options = null)
    {
        var path = DatabaseField(edit == CellEdit.Text ? nameof(Editable) : edit.ToString(), "Change it on a page of its own.");
        var property = path.Property!;
        if (!path.IsOwn || property.IsPrimaryKey() || property.IsConcurrencyToken || property.ValueGenerated is ValueGenerated.OnAddOrUpdate or ValueGenerated.OnUpdate)
        {
            throw Wrong("can't be changed in the list: only a column of the row itself can, and not its key or a value that the database makes.");
        }

        if (edit is CellEdit.Text or CellEdit.Textarea && ListEditor.ItemOf(typeof(TValue)) is not null)
        {
            throw Wrong("holds a list, so it needs a Checkbox.");
        }

        Edit = edit;
        EditFields = new[] { new EditField(property, Title) };
        EditOptions = options;
        return this;
    }

    internal GridColumn<T, TValue> EditSwitches(IReadOnlyList<EditField> fields)
    {
        Edit = CellEdit.Switch;
        EditFields = fields;
        return this;
    }

    private GridColumn<T, TValue> LookLike(CellLook look)
    {
        if (Look != CellLook.Auto && Look != look)
        {
            throw Wrong($"can't show its value both as {Look} and as {look}.");
        }

        Look = look;
        return this;
    }

    private ValuePath<T> DatabaseField(string option, string hint) =>
        Path?.Property is null ? throw Wrong($"is not a column of the database, so it can't be {option}. {hint}") : Path;

    private void NeedNumber(string option)
    {
        if (!ValueText.IsNumber(typeof(TValue)))
        {
            throw Wrong($"is not a number, so it has no {option}.");
        }
    }

    private InvalidOperationException Wrong(string problem) => new($"The column \"{Title}\" {problem}");
}

/// <summary>Reads and makes the lists that a field can hold.</summary>
internal static class ListEditor
{
    /// <summary>The type of the items of a list that a cell can change, or null for another type.</summary>
    public static Type? ItemOf(Type type) =>
        type == typeof(string) || type == typeof(byte[]) ? null
        : type.IsArray ? type.GetElementType()
        : type.IsGenericType && type.GetGenericArguments() is [var item] && type.IsAssignableFrom(typeof(List<>).MakeGenericType(item)) ? item
        : null;

    public static object Make(Type type, IReadOnlyList<object?> items)
    {
        var item = ItemOf(type)!;
        if (type.IsArray)
        {
            var array = Array.CreateInstance(item, items.Count);
            for (var i = 0; i < items.Count; i++)
            {
                array.SetValue(items[i], i);
            }

            return array;
        }

        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(item))!;
        foreach (var value in items)
        {
            list.Add(value);
        }

        return list;
    }
}
