using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Metadata;
using SuperAdmin.Panel.Internal;

namespace SuperAdmin.Panel;

/// <summary>The kinds of items that a form holds.</summary>
internal enum FormInput
{
    Text,
    Textarea,
    Email,
    Url,
    Phone,
    Ip,
    Color,
    Password,
    Hidden,
    Icon,
    Timezone,
    Number,
    Decimal,
    Currency,
    Rate,
    Slider,
    Year,
    Month,
    Date,
    Datetime,
    Time,
    Select,
    Radio,
    MultipleSelect,
    Checkbox,
    Listbox,
    Switch,
    Tags,
    List,
    KeyValue,
    File,
    Image,
    MultipleFile,
    MultipleImage,
    BelongsTo,
    BelongsToMany,
    Display,
    HasMany,
    Rows,
    Embeds,

    // Items that write nothing themselves.
    Divider,
    Html,
    Fieldset,
    Tab,
    Row,
}

/// <summary>
/// One item of a form: an input, or a part of the layout such as a tab. Its methods return the item, so calls can be chained.
/// </summary>
public abstract class FormField<T>
    where T : class
{
    private protected FormField(Form<T> form, FormInput input, string label)
    {
        Form = form;
        Input = input;
        Label = label;
    }

    private protected Form<T> Form { get; }

    internal FormInput Input { get; }

    internal string Label { get; set; }

    /// <summary>The name of the input: the name of the property, such as <c>Name</c>.</summary>
    internal string Name { get; init; } = "";

    /// <summary>The property that the input writes, or null for an item that writes nothing.</summary>
    internal PropertyInfo? Member { get; init; }

    /// <summary>The column behind the property, or null when the type has no model in EF Core.</summary>
    internal IProperty? Property { get; init; }

    internal Func<T, object?> Read { get; init; } = _ => null;

    internal Action<T, object?>? Write { get; init; }

    /// <summary>The type of the value, such as <c>decimal?</c>.</summary>
    internal Type ValueType { get; init; } = typeof(object);

    internal string? HelpText { get; set; }

    internal string? PlaceholderText { get; set; }

    internal object? Initial { get; set; }

    internal bool HasInitial { get; set; }

    internal bool? IsRequiredSet { get; set; }

    internal List<Func<T, object?, string?>> Checks { get; } = new();

    internal bool IsUnique { get; set; }

    internal bool IsConfirmed { get; set; }

    internal OptionList? Choices { get; set; }

    internal bool IsReadonly { get; set; }

    internal bool IsDisabled { get; set; }

    internal string? PrependText { get; set; }

    internal string? AppendText { get; set; }

    internal decimal? Low { get; set; }

    internal decimal? High { get; set; }

    internal decimal? StepSize { get; set; }

    /// <summary>"buttons" or "cards" for radio buttons and checkboxes.</summary>
    internal string? Style { get; set; }

    /// <summary>The width in a row, from 1 to 12, or 0 for an even share.</summary>
    internal int Span { get; set; }

    internal int Lines { get; set; } = 4;

    internal string? Folder { get; set; }

    internal IReadOnlyList<string>? Extensions { get; set; }

    internal long MostBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>The second input of a range, such as the end date.</summary>
    internal FormField<T>? End { get; set; }

    /// <summary>The items of a tab, a row or a fieldset.</summary>
    internal List<FormField<T>> Members { get; } = new();

    internal bool IsCollapsed { get; set; }

    internal string? Content { get; set; }

    /// <summary>The items that show only when this input has one of the values.</summary>
    internal List<(object? Value, List<FormField<T>> Items)> Conditions { get; } = new();

    internal INestedPart<T>? Nested { get; set; }

    internal IRelatedPart<T>? Related { get; set; }

    /// <summary>Makes a password into what the database keeps.</summary>
    internal Func<T, string, string>? Hasher { get; set; }

    /// <summary>The content of a Display item.</summary>
    internal Func<T, object?>? Shown { get; set; }

    internal bool IsLayout => Input >= FormInput.Divider;

    /// <summary>The item can't be changed: it shows its value, and a request can't write it.</summary>
    internal bool IsLocked => IsReadonly || IsDisabled || Input == FormInput.Display;

    internal bool IsList => Input is FormInput.MultipleSelect or FormInput.Checkbox or FormInput.Listbox or FormInput.Tags or FormInput.List
        or FormInput.MultipleFile or FormInput.MultipleImage or FormInput.BelongsToMany;

    internal bool IsFile => Input is FormInput.File or FormInput.Image or FormInput.MultipleFile or FormInput.MultipleImage;

    internal bool HasChoices => Input is FormInput.Select or FormInput.Radio or FormInput.MultipleSelect or FormInput.Checkbox or FormInput.Listbox
        or FormInput.BelongsTo or FormInput.BelongsToMany or FormInput.Timezone;

    /// <summary>Whether the admin must enter a value. Without a choice of the application, it follows the property.</summary>
    internal bool IsRequired
    {
        get
        {
            if (IsRequiredSet is { } set)
            {
                return set;
            }

            if (IsLayout || IsLocked || IsList || Input is FormInput.Switch or FormInput.Hidden or FormInput.KeyValue or FormInput.HasMany or FormInput.Rows or FormInput.Embeds)
            {
                return false;
            }

            if (Member?.GetCustomAttribute<System.ComponentModel.DataAnnotations.RequiredAttribute>() is not null)
            {
                return true;
            }

            if (Input == FormInput.BelongsTo)
            {
                return Related!.IsRequired;
            }

            var type = ValueType;
            if (type.IsValueType)
            {
                return Nullable.GetUnderlyingType(type) is null && type != typeof(bool);
            }

            return Property is { } property ? !property.IsNullable
                : Member is not null && new NullabilityInfoContext().Create(Member).WriteState == NullabilityState.NotNull;
        }
    }
}

/// <summary>An input of a form, for a value of the type <typeparamref name="TValue"/>.</summary>
public sealed class FormField<T, TValue> : FormField<T>
    where T : class
{
    internal FormField(Form<T> form, FormInput input, string label)
        : base(form, input, label)
    {
    }

    /// <summary>A line of text below the input.</summary>
    public FormField<T, TValue> Help(string text)
    {
        HelpText = text;
        return this;
    }

    /// <summary>The grey text in the empty input.</summary>
    public FormField<T, TValue> Placeholder(string text)
    {
        PlaceholderText = text;
        return this;
    }

    /// <summary>The value on the create page.</summary>
    public FormField<T, TValue> Default(TValue value)
    {
        Initial = value;
        HasInitial = true;
        return this;
    }

    /// <summary>The admin must enter a value.</summary>
    public FormField<T, TValue> Required()
    {
        IsRequiredSet = true;
        return this;
    }

    /// <summary>The admin may leave the input empty, though the property says otherwise.</summary>
    public FormField<T, TValue> Optional()
    {
        IsRequiredSet = false;
        return this;
    }

    /// <summary>
    /// A check of your own, after the type, the choices and the data annotations: return the message, or null when the value is fine.
    /// <code>form.Decimal(p => p.Price).Validate((product, price) => price &lt; 0 ? "A price can't be below 0." : null);</code>
    /// The row has the values of the other inputs already.
    /// </summary>
    public FormField<T, TValue> Validate(Func<T, TValue, string?> check)
    {
        ArgumentNullException.ThrowIfNull(check);
        Checks.Add((row, value) => check(row, (TValue)value!));
        return this;
    }

    /// <summary>No other row may have the same value.</summary>
    public FormField<T, TValue> Unique()
    {
        Form.NeedsColumn(this, nameof(Unique));
        IsUnique = true;
        return this;
    }

    /// <summary>Asks for the value twice. For passwords and email addresses.</summary>
    public FormField<T, TValue> Confirmed()
    {
        IsConfirmed = true;
        return this;
    }

    /// <summary>The choices of a select, radio buttons or checkboxes.</summary>
    public FormField<T, TValue> Options(params PanelOption[] options)
    {
        Choices = OptionList.Of(options.Select(o => (o.Value, o.Label)).ToArray());
        return this;
    }

    /// <summary>The choices of a select, radio buttons or checkboxes: <c>.Options(("S", "Small"), ("M", "Medium"))</c>.</summary>
    public FormField<T, TValue> Options<TOption>(params (TOption Value, string Label)[] options)
    {
        Choices = OptionList.Of(options);
        return this;
    }

    /// <summary>
    /// Choices loaded for each request:
    /// <code>.Options(c => c.Get&lt;ShopDbContext&gt;().Categories.OrderBy(x => x.Name).Select(x => new PanelOption(x.Id, x.Name)))</code>
    /// </summary>
    public FormField<T, TValue> Options(Func<PanelContext, IQueryable<PanelOption>> options)
    {
        Choices = OptionList.Of(options);
        return this;
    }

    /// <summary>Shows the value, which can't be changed. A request that sends it anyway changes nothing.</summary>
    public FormField<T, TValue> Readonly()
    {
        IsReadonly = true;
        return this;
    }

    /// <summary>Shows the input greyed out. A request that sends it anyway changes nothing.</summary>
    public FormField<T, TValue> Disable()
    {
        IsDisabled = true;
        return this;
    }

    /// <summary>Text or an icon class such as <c>icon-user</c> before the input.</summary>
    public FormField<T, TValue> Prepend(string text)
    {
        PrependText = text;
        return this;
    }

    /// <summary>Text after the input, such as a unit.</summary>
    public FormField<T, TValue> Append(string text)
    {
        AppendText = text;
        return this;
    }

    /// <summary>The lowest and highest number. The server checks them too.</summary>
    public FormField<T, TValue> Range(decimal low, decimal high)
    {
        if (low > high)
        {
            throw new ArgumentException("The low end is above the high end.", nameof(low));
        }

        Low = low;
        High = high;
        return this;
    }

    /// <summary>The step of a number or a slider, such as 0.5.</summary>
    public FormField<T, TValue> Step(decimal step)
    {
        if (step <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(step), "The step must be above 0.");
        }

        StepSize = step;
        return this;
    }

    /// <summary>Radio buttons or checkboxes as a row of buttons.</summary>
    public FormField<T, TValue> Buttons()
    {
        Style = "buttons";
        return this;
    }

    /// <summary>Radio buttons or checkboxes as cards.</summary>
    public FormField<T, TValue> Cards()
    {
        Style = "cards";
        return this;
    }

    /// <summary>The width in a <see cref="Form{T}.Row"/>, from 1 to 12. Without it, the inputs of a row share it evenly.</summary>
    public FormField<T, TValue> Width(int columns)
    {
        if (columns is < 1 or > 12)
        {
            throw new ArgumentOutOfRangeException(nameof(columns), "A width is from 1 to 12.");
        }

        Span = columns;
        return this;
    }

    /// <summary>The height of a text area, in lines.</summary>
    public FormField<T, TValue> Rows(int lines)
    {
        Lines = Math.Clamp(lines, 2, 40);
        return this;
    }

    /// <summary>The folder of the uploaded files, such as <c>covers</c>.</summary>
    public FormField<T, TValue> Directory(string folder)
    {
        Folder = FileRules.Folder(folder);
        return this;
    }

    /// <summary>The file types that the input takes, such as <c>.pdf</c>. HTML, SVG and script files are never taken.</summary>
    public FormField<T, TValue> Accept(params string[] extensions)
    {
        Extensions = FileRules.Extensions(extensions);
        return this;
    }

    /// <summary>The largest file, in bytes. The default is 10 MB.</summary>
    public FormField<T, TValue> MaxSize(long bytes)
    {
        MostBytes = bytes > 0 ? bytes : throw new ArgumentOutOfRangeException(nameof(bytes));
        return this;
    }

    /// <summary>
    /// How a password becomes what the database keeps. The default is the hash of ASP.NET Core Identity (<c>PasswordHasher</c>).
    /// </summary>
    public FormField<T, TValue> Hash(Func<T, string, string> hash)
    {
        Hasher = hash ?? throw new ArgumentNullException(nameof(hash));
        return this;
    }

    /// <summary>Starts a fieldset closed.</summary>
    public FormField<T, TValue> Collapsed()
    {
        IsCollapsed = true;
        return this;
    }

    /// <summary>
    /// Inputs that show only while this input has the value. Inputs that don't show are not checked and not saved.
    /// <code>form.Radio(p => p.Kind).When(Kind.Video, f => f.Url(p => p.VideoUrl));</code>
    /// </summary>
    public FormField<T, TValue> When(TValue value, Action<Form<T>> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        if (IsList || IsLayout || Nested is not null || IsFile)
        {
            throw new InvalidOperationException($"\"{Label}\" can't show other inputs: When needs an input of one value.");
        }

        Conditions.Add((value, Form.Part(build)));
        return this;
    }
}

/// <summary>A tab, a row or a fieldset of a form, or a line or text between the inputs.</summary>
public sealed class FormSection<T>
    where T : class
{
    internal FormSection(FormField<T> item) => Item = item;

    internal FormField<T> Item { get; }

    /// <summary>Starts a fieldset closed.</summary>
    public FormSection<T> Collapsed()
    {
        Item.IsCollapsed = true;
        return this;
    }

    /// <summary>The width in a row, from 1 to 12.</summary>
    public FormSection<T> Width(int columns)
    {
        Item.Span = columns is >= 1 and <= 12 ? columns : throw new ArgumentOutOfRangeException(nameof(columns));
        return this;
    }
}

/// <summary>The rows of a HasMany, Rows or Embeds item, which have a form of their own.</summary>
internal interface INestedPart<T>
    where T : class
{
    void Check();

    Task<string> HtmlAsync(T row, FormRequest request, string name);

    /// <summary>Reads the rows from the request into the row, and checks them.</summary>
    Task BindAsync(T row, FormRequest request, string name);
}

/// <summary>The rows of another entity that a BelongsTo or BelongsToMany item offers.</summary>
internal interface IRelatedPart<T>
    where T : class
{
    bool IsRequired { get; }

    /// <summary>The choices, with the keys of the rows as text.</summary>
    Task<IReadOnlyList<PanelOption>> OptionsAsync(FormRequest request);

    /// <summary>The keys of the related rows of the row, as text.</summary>
    IReadOnlyList<string> Chosen(T row);

    /// <summary>Gives the row the related rows of these keys. Returns false when one does not exist.</summary>
    Task<bool> SetAsync(T row, IReadOnlyList<string> keys, FormRequest request);
}
