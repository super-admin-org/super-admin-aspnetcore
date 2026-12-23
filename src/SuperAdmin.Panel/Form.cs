using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Metadata;
using SuperAdmin.Panel.Internal;

namespace SuperAdmin.Panel;

/// <summary>
/// The create and edit pages of a resource:
/// <code>
/// protected override void Form(Form&lt;Product&gt; form)
/// {
///     form.Text(p => p.Name).Required();
///     form.BelongsTo(p => p.Category, c => c.Name);
///     form.Decimal(p => p.Price).Prepend("$").Range(0, 100000);
///     form.Image(p => p.Photo).Directory("products");
///     form.Switch(p => p.Published);
/// }
/// </code>
/// A request writes only the properties that the form shows. A mistake, such as a switch for a text, stops the application when it
/// starts, with a message.
/// </summary>
public sealed class Form<T>
    where T : class
{
    /// <summary>The inputs that the form of a HasMany, Rows or Embeds can hold: those that send one value.</summary>
    private static readonly HashSet<FormInput> RowInputs = new()
    {
        FormInput.Text, FormInput.Textarea, FormInput.Email, FormInput.Url, FormInput.Phone, FormInput.Ip, FormInput.Color, FormInput.Number,
        FormInput.Decimal, FormInput.Currency, FormInput.Year, FormInput.Month, FormInput.Date, FormInput.Datetime, FormInput.Time,
        FormInput.Select, FormInput.Switch, FormInput.Hidden,
    };

    private List<FormField<T>> _target;

    internal Form(IEntityType? entity, bool isNested = false)
    {
        Entity = entity;
        IsNested = isNested;
        _target = Items;
    }

    internal IEntityType? Entity { get; }

    internal bool IsNested { get; }

    /// <summary>The items at the top of the form, in their order.</summary>
    internal List<FormField<T>> Items { get; } = new();

    /// <summary>The relationships that the edit page loads.</summary>
    internal List<string> Includes { get; } = new();

    internal bool CanCreate { get; private set; } = true;

    internal bool CanEdit { get; private set; } = true;

    /// <summary>Every item, inside tabs, rows, fieldsets and conditions too.</summary>
    internal IEnumerable<FormField<T>> All => Walk(Items);

    // Text

    /// <summary>A line of text.</summary>
    public FormField<T, TValue> Text<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FormInput.Text, field, label, Texts);

    /// <summary>A box of several lines.</summary>
    public FormField<T, TValue> Textarea<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FormInput.Textarea, field, label, Texts);

    /// <summary>An email address. The server checks its form.</summary>
    public FormField<T, TValue> Email<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FormInput.Email, field, label, Texts);

    /// <summary>A web address that starts with http:// or https://.</summary>
    public FormField<T, TValue> Url<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FormInput.Url, field, label, Texts);

    /// <summary>A phone number.</summary>
    public FormField<T, TValue> Phone<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FormInput.Phone, field, label, Texts);

    /// <summary>An IPv4 or IPv6 address.</summary>
    public FormField<T, TValue> Ip<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FormInput.Ip, field, label, Texts);

    /// <summary>A colour, kept as <c>#rrggbb</c>.</summary>
    public FormField<T, TValue> Color<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FormInput.Color, field, label, Texts);

    /// <summary>
    /// A password. The database keeps its hash, and the page never shows it. On the edit page an empty input keeps the old password.
    /// </summary>
    public FormField<T, TValue> Password<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FormInput.Password, field, label, Texts);

    /// <summary>An icon class, such as <c>icon-user</c>, with a preview.</summary>
    public FormField<T, TValue> Icon<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FormInput.Icon, field, label, Texts);

    /// <summary>A time zone of the server, such as <c>Asia/Dhaka</c>.</summary>
    public FormField<T, TValue> Timezone<TValue>(Expression<Func<T, TValue>> field, string? label = null)
    {
        var item = Add(FormInput.Timezone, field, label, Texts);
        item.Choices = OptionList.Of(TimeZoneInfo.GetSystemTimeZones().Select(z => (z.Id, z.Id)).OrderBy(z => z.Item1, StringComparer.Ordinal).ToArray());
        return item;
    }

    /// <summary>A value that the page keeps without showing it.</summary>
    public FormField<T, TValue> Hidden<TValue>(Expression<Func<T, TValue>> field) => Add(FormInput.Hidden, field, null, Scalars);

    // Numbers

    /// <summary>A number.</summary>
    public FormField<T, TValue> Number<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FormInput.Number, field, label, Numbers);

    /// <summary>A number with decimals.</summary>
    public FormField<T, TValue> Decimal<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FormInput.Decimal, field, label, Numbers);

    /// <summary>An amount of money, with <c>$</c> in front unless <c>Prepend</c> names another sign.</summary>
    public FormField<T, TValue> Currency<TValue>(Expression<Func<T, TValue>> field, string? label = null)
    {
        var item = Add(FormInput.Currency, field, label, Numbers);
        item.PrependText = "$";
        return item;
    }

    /// <summary>Stars from 1 to 5, or to the high end of <c>Range</c>.</summary>
    public FormField<T, TValue> Rate<TValue>(Expression<Func<T, TValue>> field, string? label = null)
    {
        var item = Add(FormInput.Rate, field, label, Wholes);
        item.Low = 1;
        item.High = 5;
        return item;
    }

    /// <summary>A slider from 0 to 100, or over <c>Range</c>.</summary>
    public FormField<T, TValue> Slider<TValue>(Expression<Func<T, TValue>> field, string? label = null)
    {
        var item = Add(FormInput.Slider, field, label, Numbers);
        item.Low = 0;
        item.High = 100;
        return item;
    }

    /// <summary>A year, such as 2026.</summary>
    public FormField<T, TValue> Year<TValue>(Expression<Func<T, TValue>> field, string? label = null)
    {
        var item = Add(FormInput.Year, field, label, Wholes);
        item.Low = 1;
        item.High = 9999;
        return item;
    }

    // Dates

    /// <summary>A month: a text such as <c>2026-05</c>, or the first day of the month.</summary>
    public FormField<T, TValue> Month<TValue>(Expression<Func<T, TValue>> field, string? label = null) =>
        Add(FormInput.Month, field, label, t => t == typeof(string) || t == typeof(DateOnly) || t == typeof(DateTime), "a text, a DateOnly or a DateTime");

    /// <summary>A day.</summary>
    public FormField<T, TValue> Date<TValue>(Expression<Func<T, TValue>> field, string? label = null) =>
        Add(FormInput.Date, field, label, t => t == typeof(DateOnly) || t == typeof(DateTime) || t == typeof(DateTimeOffset), "a date");

    /// <summary>A day and a time.</summary>
    public FormField<T, TValue> Datetime<TValue>(Expression<Func<T, TValue>> field, string? label = null) =>
        Add(FormInput.Datetime, field, label, t => t == typeof(DateTime) || t == typeof(DateTimeOffset), "a DateTime or a DateTimeOffset");

    /// <summary>A time of the day.</summary>
    public FormField<T, TValue> Time<TValue>(Expression<Func<T, TValue>> field, string? label = null) =>
        Add(FormInput.Time, field, label, t => t == typeof(TimeOnly) || t == typeof(TimeSpan), "a TimeOnly or a TimeSpan");

    /// <summary>Two days in one row, from and to. The server checks that the end is not before the start.</summary>
    public FormField<T, TValue> DateRange<TValue>(Expression<Func<T, TValue>> start, Expression<Func<T, TValue>> end, string? label = null) =>
        Range(Date(start, label), Date(end));

    /// <summary>Two moments in one row, from and to.</summary>
    public FormField<T, TValue> DatetimeRange<TValue>(Expression<Func<T, TValue>> start, Expression<Func<T, TValue>> end, string? label = null) =>
        Range(Datetime(start, label), Datetime(end));

    /// <summary>Two times of the day in one row, from and to.</summary>
    public FormField<T, TValue> TimeRange<TValue>(Expression<Func<T, TValue>> start, Expression<Func<T, TValue>> end, string? label = null) =>
        Range(Time(start, label), Time(end));

    // Choices

    /// <summary>A menu of choices. An enum and a bool bring theirs; others need <c>Options</c>.</summary>
    public FormField<T, TValue> Select<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Choice(FormInput.Select, field, label);

    /// <summary>A radio button for each choice.</summary>
    public FormField<T, TValue> Radio<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Choice(FormInput.Radio, field, label);

    /// <summary>A menu that takes several choices, for a list such as <c>List&lt;string&gt;</c>.</summary>
    public FormField<T, TValue> MultipleSelect<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Choices(FormInput.MultipleSelect, field, label);

    /// <summary>A checkbox for each choice, for a list such as <c>List&lt;string&gt;</c>.</summary>
    public FormField<T, TValue> Checkbox<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Choices(FormInput.Checkbox, field, label);

    /// <summary>Two boxes, the choices and the chosen ones, with buttons to move them.</summary>
    public FormField<T, TValue> Listbox<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Choices(FormInput.Listbox, field, label);

    /// <summary>A switch for a bool.</summary>
    public FormField<T, TValue> Switch<TValue>(Expression<Func<T, TValue>> field, string? label = null) =>
        Add(FormInput.Switch, field, label, t => t == typeof(bool), "a bool");

    /// <summary>Words that the admin types, each one a tag, for a list of texts. <c>Options</c> suggests some.</summary>
    public FormField<T, TValue> Tags<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FormInput.Tags, field, label, TextLists, "a list of texts");

    /// <summary>A list of texts, one input for each, with buttons to add and remove them.</summary>
    public FormField<T, TValue> List<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FormInput.List, field, label, TextLists, "a list of texts");

    /// <summary>Pairs of a key and a value, for a <c>Dictionary&lt;string, string&gt;</c>.</summary>
    public FormField<T, TValue> KeyValue<TValue>(Expression<Func<T, TValue>> field, string? label = null) =>
        Add(FormInput.KeyValue, field, label, t => t.IsAssignableFrom(typeof(Dictionary<string, string>)), "a Dictionary<string, string>");

    // Files

    /// <summary>A file. The property keeps its path, such as <c>manuals/3f2a….pdf</c>.</summary>
    public FormField<T, TValue> File<TValue>(Expression<Func<T, TValue>> field, string? label = null) => Add(FormInput.File, field, label, Texts);

    /// <summary>A picture: JPEG, PNG, GIF, WebP or AVIF. The property keeps its path.</summary>
    public FormField<T, TValue> Image<TValue>(Expression<Func<T, TValue>> field, string? label = null)
    {
        var item = Add(FormInput.Image, field, label, Texts);
        item.Extensions = FileRules.Images;
        return item;
    }

    /// <summary>Several files, for a list of texts.</summary>
    public FormField<T, TValue> MultipleFile<TValue>(Expression<Func<T, TValue>> field, string? label = null) =>
        Add(FormInput.MultipleFile, field, label, TextLists, "a list of texts");

    /// <summary>Several pictures, for a list of texts.</summary>
    public FormField<T, TValue> MultipleImage<TValue>(Expression<Func<T, TValue>> field, string? label = null)
    {
        var item = Add(FormInput.MultipleImage, field, label, TextLists, "a list of texts");
        item.Extensions = FileRules.Images;
        return item;
    }

    // Relationships

    /// <summary>
    /// A menu of the rows of another entity, for a relationship such as <c>p => p.Category</c>. It writes the foreign key.
    /// <code>form.BelongsTo(p => p.Category, c => c.Name);</code>
    /// </summary>
    public FormField<T, object?> BelongsTo<TRelated>(Expression<Func<T, TRelated?>> relationship, Expression<Func<TRelated, string?>> label, string? title = null)
        where TRelated : class
    {
        var member = MemberOf(relationship, "BelongsTo");
        var navigation = Entity?.FindNavigation(member.Name);
        if (navigation is null || navigation.IsCollection || !navigation.IsOnDependent || navigation.ForeignKey.Properties is not [var key] || key.PropertyInfo is null)
        {
            throw new InvalidOperationException($"BelongsTo(\"{member.Name}\") needs a relationship to one row, with a foreign key of one property on {typeof(T).Name}.");
        }

        var related = new RelatedPart<T, TRelated>(navigation, label, key);
        return Place(new FormField<T, object?>(this, FormInput.BelongsTo, title ?? ValueText.TitleOf(member))
        {
            Name = key.Name,
            Member = key.PropertyInfo,
            Property = key,
            ValueType = key.ClrType,
            Read = Getter(key.PropertyInfo),
            Write = Setter(key.PropertyInfo),
        }, related);
    }

    /// <summary>
    /// A menu of the rows of the same tree, for the parent of a row in a resource that shows a tree. A new row, or a row that
    /// gets a new parent, goes to the end of its siblings.
    /// <code>form.TreeParent(c => c.ParentId);</code>
    /// </summary>
    public FormField<T, object?> TreeParent<TKey>(Expression<Func<T, TKey>> parent, string? title = null)
    {
        var member = MemberOf(parent, "TreeParent");
        var property = Entity?.FindProperty(member.Name)
                       ?? throw new InvalidOperationException($"TreeParent(\"{member.Name}\") needs a property of {typeof(T).Name} that the database maps.");
        var item = Place(new FormField<T, object?>(this, FormInput.BelongsTo, title ?? "Parent")
        {
            Name = property.Name,
            Member = member,
            Property = property,
            ValueType = property.ClrType,
            Read = Getter(member),
            Write = Setter(member),
        }, new TreeParentPart<T>(property));
        item.PlaceholderText = "None (at the top)";
        return item;
    }

    /// <summary>Gives the TreeParent items the tree of the resource. Refuses one when the resource shows no tree.</summary>
    internal void BindTree(Tree<T>? tree)
    {
        foreach (var part in All.Select(i => i.Related).OfType<TreeParentPart<T>>())
        {
            if (tree is null)
            {
                throw new InvalidOperationException($"TreeParent(\"{part.Name}\") needs a resource that shows a tree: override Tree.");
            }

            if (part.Name != tree.ParentProperty.Name)
            {
                throw new InvalidOperationException($"TreeParent(\"{part.Name}\") must name the parent of the tree, {tree.ParentProperty.Name}.");
            }

            part.Tree = tree;
        }
    }

    /// <summary>
    /// Checkboxes in a menu for the rows of another entity, for a many-to-many relationship such as <c>p => p.Tags</c>.
    /// <code>form.BelongsToMany(p => p.Tags, t => t.Name);</code>
    /// </summary>
    public FormField<T, List<string>> BelongsToMany<TRelated>(Expression<Func<T, IEnumerable<TRelated>>> relationship, Expression<Func<TRelated, string?>> label, string? title = null)
        where TRelated : class
    {
        var member = MemberOf(relationship, "BelongsToMany");
        if (Entity?.FindSkipNavigation(member.Name) is not { } navigation)
        {
            throw new InvalidOperationException($"BelongsToMany(\"{member.Name}\") needs a many-to-many relationship of {typeof(T).Name}.");
        }

        var related = new ManyPart<T, TRelated>(navigation, member, label);
        Includes.Add(member.Name);
        return Place(new FormField<T, List<string>>(this, FormInput.BelongsToMany, title ?? ValueText.TitleOf(member))
        {
            Name = member.Name,
            Member = member,
            ValueType = typeof(List<string>),
        }, related);
    }

    /// <summary>
    /// A table of the rows of a one-to-many relationship, with buttons to add and remove rows. Removed rows are deleted.
    /// <code>form.HasMany(p => p.Variants, variant => { variant.Text(v => v.Sku); variant.Decimal(v => v.Price); });</code>
    /// </summary>
    public FormField<T, object?> HasMany<TChild>(Expression<Func<T, IEnumerable<TChild>>> relationship, Action<Form<TChild>> build, string? title = null)
        where TChild : class
    {
        var member = MemberOf(relationship, "HasMany");
        if (Entity?.FindNavigation(member.Name) is not { IsCollection: true, IsOnDependent: false } navigation || navigation.TargetEntityType.IsOwned())
        {
            throw new InvalidOperationException($"HasMany(\"{member.Name}\") needs a one-to-many relationship of {typeof(T).Name}.");
        }

        Includes.Add(member.Name);
        return Nest(FormInput.HasMany, member, title, new NestedPart<T, TChild>(NestedKind.HasMany, member, navigation.TargetEntityType, navigation, Build(navigation.TargetEntityType, build)));
    }

    /// <summary>
    /// A table of objects that a property of the row keeps, such as <c>List&lt;Step&gt;</c> stored as JSON or as owned rows.
    /// </summary>
    public FormField<T, object?> Rows<TItem>(Expression<Func<T, IEnumerable<TItem>?>> field, Action<Form<TItem>> build, string? title = null)
        where TItem : class, new()
    {
        var member = MemberOf(field, "Rows");
        if (member.GetSetMethod() is null || !member.PropertyType.IsAssignableFrom(typeof(List<TItem>)))
        {
            throw new InvalidOperationException($"Rows(\"{member.Name}\") needs a property that takes a List<{typeof(TItem).Name}>.");
        }

        var target = Entity?.FindNavigation(member.Name)?.TargetEntityType;
        return Nest(FormInput.Rows, member, title, new NestedPart<T, TItem>(NestedKind.Rows, member, target, null, Build(target, build)));
    }

    /// <summary>The inputs of an object that a property of the row keeps, such as an address stored as JSON or as an owned row.</summary>
    public FormField<T, object?> Embeds<TItem>(Expression<Func<T, TItem?>> field, Action<Form<TItem>> build, string? title = null)
        where TItem : class, new()
    {
        var member = MemberOf(field, "Embeds");
        if (member.GetSetMethod() is null)
        {
            throw new InvalidOperationException($"Embeds(\"{member.Name}\") needs a property with a setter.");
        }

        var target = Entity?.FindNavigation(member.Name)?.TargetEntityType;
        return Nest(FormInput.Embeds, member, title, new NestedPart<T, TItem>(NestedKind.Embeds, member, target, null, Build(target, build)));
    }

    // Showing and layout

    /// <summary>Shows a value that can't be changed, such as <c>p => p.Category!.Name</c> or <c>p => p.Orders.Count</c>.</summary>
    public FormField<T, TValue> Display<TValue>(Expression<Func<T, TValue>> value, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        var path = Entity is null ? null : ValuePath<T>.Of(Entity, value);
        if (path is not null)
        {
            Includes.AddRange(path.Includes.Where(i => !Includes.Contains(i)));
        }

        var read = path?.Read ?? Compiled(value);
        var item = new FormField<T, TValue>(this, FormInput.Display, label ?? path?.Title() ?? throw new InvalidOperationException($"\"{value.Body}\" needs a label."))
        {
            Name = "display-" + (All.Count(i => i.Input == FormInput.Display) + 1),
            Read = read,
            ValueType = typeof(TValue),
        };
        item.Shown = read;
        _target.Add(item);
        return item;
    }

    /// <summary>A line between the inputs, with a title when one is given.</summary>
    public FormSection<T> Divider(string? title = null) => Section(FormInput.Divider, title ?? "", null);

    /// <summary>Markup of your own between the inputs. It is not escaped, so it must come from your application.</summary>
    public FormSection<T> Html(string content, string? label = null)
    {
        var section = Section(FormInput.Html, label ?? "", null);
        section.Item.Content = content ?? "";
        return section;
    }

    /// <summary>A box around some inputs, with a title. <c>.Collapsed()</c> starts it closed.</summary>
    public FormSection<T> Fieldset(string title, Action<Form<T>> build) => Section(FormInput.Fieldset, title, build);

    /// <summary>
    /// A tab. When the form has tabs, every item at its top belongs to one. A tab that holds a problem opens when the page shows the problems.
    /// </summary>
    public FormSection<T> Tab(string title, Action<Form<T>> build)
    {
        if (_target != Items || IsNested)
        {
            throw new InvalidOperationException($"The tab \"{title}\" is inside another item. Tabs belong at the top of the form.");
        }

        return Section(FormInput.Tab, title, build);
    }

    /// <summary>Inputs side by side. <c>.Width(4)</c> on an input gives it 4 of the 12 parts of the row.</summary>
    public FormSection<T> Row(Action<Form<T>> build) => Section(FormInput.Row, "", build);

    /// <summary>The list has no New button and the form no create page.</summary>
    public Form<T> DisableCreate()
    {
        CanCreate = false;
        return this;
    }

    /// <summary>The list has no Edit buttons and the form no edit page.</summary>
    public Form<T> DisableEdit()
    {
        CanEdit = false;
        return this;
    }

    internal List<FormField<T>> Part(Action<Form<T>> build)
    {
        var outer = _target;
        var list = new List<FormField<T>>();
        _target = list;
        try
        {
            build(this);
        }
        finally
        {
            _target = outer;
        }

        return list;
    }

    internal void NeedsColumn(FormField<T> item, string option)
    {
        if (item.Property is null || item.Member is null)
        {
            throw new InvalidOperationException($"\"{item.Label}\" has no column of the database, so it can't be {option}.");
        }
    }

    /// <summary>Checks what only shows once the form is complete.</summary>
    internal void Check()
    {
        if (Items.Any(i => i.Input == FormInput.Tab) && Items.Any(i => i.Input != FormInput.Tab))
        {
            throw new InvalidOperationException("The form has tabs, so every item at its top must be in a tab.");
        }

        if (All.Where(i => !i.IsLayout && i.Input != FormInput.Display).GroupBy(i => i.Name).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw new InvalidOperationException($"The form has two inputs for \"{twice.Key}\".");
        }

        foreach (var item in All)
        {
            if (IsNested && !RowInputs.Contains(item.Input) && item.Input != FormInput.Display)
            {
                throw new InvalidOperationException($"\"{item.Label}\" is a {item.Input} input, which the rows of a HasMany, Rows or Embeds can't hold.");
            }

            if (item.Input is FormInput.Select or FormInput.Radio or FormInput.MultipleSelect or FormInput.Checkbox or FormInput.Listbox && item.Choices is null)
            {
                item.Choices = OptionList.Of(item.IsList ? ListEditor.ItemOf(item.ValueType)! : item.ValueType)
                               ?? throw new InvalidOperationException($"\"{item.Label}\" needs its choices: add .Options(...).");
            }

            if (item.Input == FormInput.Switch && item.Conditions.Count > 0 && item.Conditions.Any(c => c.Value is not bool))
            {
                throw new InvalidOperationException($"\"{item.Label}\" is a switch, so When needs true or false.");
            }

            item.Nested?.Check();
        }
    }

    private static IEnumerable<FormField<T>> Walk(IEnumerable<FormField<T>> items)
    {
        foreach (var item in items)
        {
            yield return item;
            foreach (var inner in Walk(item.Members.Concat(item.Conditions.SelectMany(c => c.Items))))
            {
                yield return inner;
            }

            if (item.End is not null)
            {
                yield return item.End;
            }
        }
    }

    private FormField<T, TValue> Choice<TValue>(FormInput input, Expression<Func<T, TValue>> field, string? label) => Add(input, field, label, Scalars);

    private FormField<T, TValue> Choices<TValue>(FormInput input, Expression<Func<T, TValue>> field, string? label) =>
        Add(input, field, label, t => ListEditor.ItemOf(t) is { } item && Scalars(item), "a list, such as List<string>");

    private FormField<T, TValue> Range<TValue>(FormField<T, TValue> start, FormField<T, TValue> end)
    {
        _target.Remove(end);
        start.End = end;
        end.Label = start.Label + " (to)";
        return start;
    }

    private FormSection<T> Section(FormInput input, string title, Action<Form<T>>? build)
    {
        var item = new FormField<T, object?>(this, input, title) { Name = input.ToString().ToLowerInvariant() + "-" + (All.Count(i => i.Input == input) + 1) };
        _target.Add(item);
        if (build is not null)
        {
            item.Members.AddRange(Part(build));
        }

        return new FormSection<T>(item);
    }

    private FormField<T, TValue> Place<TValue>(FormField<T, TValue> item, IRelatedPart<T> related)
    {
        item.Related = related;
        _target.Add(item);
        return item;
    }

    private FormField<T, object?> Nest(FormInput input, PropertyInfo member, string? title, INestedPart<T> nested)
    {
        var item = new FormField<T, object?>(this, input, title ?? ValueText.TitleOf(member))
        {
            Name = member.Name,
            Member = member,
            ValueType = member.PropertyType,
            Read = Getter(member),
        };
        item.Nested = nested;
        _target.Add(item);
        return item;
    }

    private static Form<TChild> Build<TChild>(IEntityType? entity, Action<Form<TChild>> build)
        where TChild : class
    {
        ArgumentNullException.ThrowIfNull(build);
        var form = new Form<TChild>(entity, isNested: true);
        build(form);
        return form;
    }

    private FormField<T, TValue> Add<TValue>(FormInput input, Expression<Func<T, TValue>> field, string? label, Func<Type, bool> fits, string? what = null)
    {
        var member = MemberOf(field, input.ToString());
        var type = Nullable.GetUnderlyingType(typeof(TValue)) ?? typeof(TValue);
        if (!fits(type))
        {
            throw new InvalidOperationException($"\"{member.Name}\" is {Article(typeof(TValue))}, so it can't have a {input} input. {input} needs {what ?? Needs(fits)}.");
        }

        if (member.GetSetMethod() is null)
        {
            throw new InvalidOperationException($"\"{member.Name}\" has no public setter, so the form can't write it.");
        }

        var property = Entity?.FindProperty(member.Name);
        if (Entity is not null && property is null && Entity.FindNavigation(member.Name) is null && Entity.FindComplexProperty(member.Name) is null && !IsNested)
        {
            throw new InvalidOperationException($"\"{member.Name}\" is not mapped to the database, so the form can't save it.");
        }

        var item = new FormField<T, TValue>(this, input, label ?? ValueText.TitleOf(member))
        {
            Name = member.Name,
            Member = member,
            Property = property,
            ValueType = typeof(TValue),
            Read = Getter(member),
            Write = Setter(member),
        };
        _target.Add(item);
        return item;
    }

    private static string Needs(Func<Type, bool> fits) =>
        fits == Texts ? "a string" : fits == Numbers ? "a number" : fits == Wholes ? "a whole number" : fits == Scalars ? "one value" : "another type";

    private static string Article(Type type)
    {
        var name = ValueText.TypeName(type);
        return ("aeiouAEIOU".Contains(name[0]) ? "an " : "a ") + name;
    }

    private static bool Texts(Type type) => type == typeof(string);

    private static bool Numbers(Type type) => ValueText.IsNumber(type);

    private static bool Wholes(Type type) => ValueText.IsWhole(type);

    private static bool Scalars(Type type) => type.IsValueType || type == typeof(string);

    private static bool TextLists(Type type) => ListEditor.ItemOf(type) == typeof(string);

    private static PropertyInfo MemberOf(LambdaExpression field, string input)
    {
        ArgumentNullException.ThrowIfNull(field);
        var body = field.Body;
        while (body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs } convert)
        {
            body = convert.Operand;
        }

        return body is MemberExpression { Member: PropertyInfo property, Expression: ParameterExpression }
            ? property
            : throw new InvalidOperationException($"{input}({field.Body}) needs a property of {typeof(T).Name} itself, such as p => p.Name.");
    }

    private static Func<T, object?> Getter(PropertyInfo member)
    {
        var row = Expression.Parameter(typeof(T), "row");
        return Expression.Lambda<Func<T, object?>>(Expression.Convert(Expression.Property(row, member), typeof(object)), row).Compile();
    }

    private static Action<T, object?> Setter(PropertyInfo member)
    {
        var row = Expression.Parameter(typeof(T), "row");
        var value = Expression.Parameter(typeof(object), "value");
        return Expression.Lambda<Action<T, object?>>(
            Expression.Assign(Expression.Property(row, member), Expression.Convert(value, member.PropertyType)), row, value).Compile();
    }

    private static Func<T, object?> Compiled(LambdaExpression value)
    {
        var read = Expression.Lambda<Func<T, object?>>(Expression.Convert(value.Body, typeof(object)), value.Parameters).Compile();
        return row =>
        {
            try
            {
                return read(row);
            }
            catch (NullReferenceException)
            {
                return null;
            }
        };
    }
}
