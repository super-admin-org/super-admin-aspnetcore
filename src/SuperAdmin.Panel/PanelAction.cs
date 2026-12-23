using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using SuperAdmin.Panel.Internal;

namespace SuperAdmin.Panel;

/// <summary>The input of an action that asks for nothing.</summary>
public sealed class NoInput
{
}

/// <summary>A button of a list that runs code on the server.</summary>
public abstract partial class PanelAction<T>
    where T : class
{
    private protected PanelAction(string key, string title, ActionFor scope)
    {
        if (!KeyPattern().IsMatch(key ?? ""))
        {
            throw new ArgumentException($"The action key \"{key}\" must have lowercase letters, digits and dashes. It is part of the action's URL.", nameof(key));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        Key = key!;
        Title = title;
        Scope = scope;
    }

    internal string Key { get; }

    internal string Title { get; }

    internal ActionFor Scope { get; }

    internal string? IconClass { get; private protected set; }

    internal bool IsDanger { get; private protected set; }

    internal string? Question { get; private protected set; }

    internal Func<T, bool>? Condition { get; private protected set; }

    internal abstract IReadOnlyList<ActionField> Fields { get; }

    /// <summary>Reads the input of the form and runs the action. Problems of the input are by the name of the field.</summary>
    internal abstract Task<(PanelResult? Result, Dictionary<string, string>? Problems)> RunAsync(IReadOnlyList<T> rows, IFormCollection form, PanelContext context);

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex KeyPattern();
}

internal enum ActionFor
{
    Row,
    Batch,
    Grid,
}

/// <summary>
/// A button of a list that runs code on the server, and asks for a <typeparamref name="TInput"/> first unless it is <see cref="NoInput"/>.
/// The dialog has an input for each public property. Data annotations name and check them:
/// <code>
/// public sealed class NoteInput
/// {
///     [Required, StringLength(500), DataType(DataType.MultilineText), Display(Name = "Your note")]
///     public string Text { get; set; } = "";
/// }
/// </code>
/// </summary>
public sealed class PanelAction<T, TInput> : PanelAction<T>
    where T : class
    where TInput : class, new()
{
    private readonly Func<IReadOnlyList<T>, TInput, PanelContext, Task<PanelResult>> _run;
    private readonly List<ActionField> _fields;

    internal PanelAction(string key, string title, ActionFor scope, Func<IReadOnlyList<T>, TInput, PanelContext, Task<PanelResult>> run)
        : base(key, title, scope)
    {
        _run = run;
        _fields = typeof(TInput).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.SetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0)
            .OrderBy(p => p.GetCustomAttribute<DisplayAttribute>()?.GetOrder() ?? 0)
            .Select(p => new ActionField(p))
            .ToList();
    }

    internal override IReadOnlyList<ActionField> Fields => _fields;

    /// <summary>The icon of the button, such as <c>icon-upload</c>.</summary>
    public PanelAction<T, TInput> Icon(string icon)
    {
        IconClass = icon;
        return this;
    }

    /// <summary>Shows the button in red.</summary>
    public PanelAction<T, TInput> Danger()
    {
        IsDanger = true;
        return this;
    }

    /// <summary>The question that the admin answers before the action runs. An action with input shows it in its dialog.</summary>
    public PanelAction<T, TInput> Confirm(string question)
    {
        Question = question;
        return this;
    }

    /// <summary>Shows the button only on the rows that fit, and refuses the others. For a row action.</summary>
    public PanelAction<T, TInput> When(Func<T, bool> condition)
    {
        if (Scope != ActionFor.Row)
        {
            throw new InvalidOperationException($"When is for row actions, and \"{Key}\" is not one.");
        }

        Condition = condition;
        return this;
    }

    /// <summary>The choices of an input, in place of a text input.</summary>
    public PanelAction<T, TInput> Options<TValue>(Expression<Func<TInput, TValue>> field, params (TValue Value, string Label)[] options) => SetOptions(field, OptionList.Of(options));

    /// <summary>Loads the choices of an input for each request.</summary>
    public PanelAction<T, TInput> Options<TValue>(Expression<Func<TInput, TValue>> field, Func<PanelContext, IQueryable<PanelOption>> options) => SetOptions(field, OptionList.Of(options));

    private PanelAction<T, TInput> SetOptions(LambdaExpression field, OptionList options)
    {
        var member = (field.Body as MemberExpression)?.Member;
        var input = _fields.FirstOrDefault(f => f.Name == member?.Name)
                    ?? throw new InvalidOperationException($"\"{field.Body}\" is not an input of the action \"{Key}\".");
        input.Options = options;
        return this;
    }

    internal override async Task<(PanelResult? Result, Dictionary<string, string>? Problems)> RunAsync(IReadOnlyList<T> rows, IFormCollection form, PanelContext context)
    {
        var input = new TInput();
        var problems = new Dictionary<string, string>();
        foreach (var field in _fields)
        {
            var type = field.Property.PropertyType;
            var text = ValueText.Clean(form["input." + field.Name]);
            if (type == typeof(bool))
            {
                field.Property.SetValue(input, text == "true");
                continue;
            }

            if (text.Length == 0 && (!type.IsValueType || Nullable.GetUnderlyingType(type) is not null))
            {
                field.Property.SetValue(input, type == typeof(string) && !field.IsNullable ? "" : null);
                continue;
            }

            if (!ValueText.TryParse(type, text, out var value, out var problem))
            {
                problems[field.Name] = problem;
                continue;
            }

            if (field.Options is { } options && !(await options.LoadAsync(context)).Any(o => ValueText.Write(o.Value) == text))
            {
                problems[field.Name] = "Choose one of the options.";
                continue;
            }

            field.Property.SetValue(input, value);
        }

        if (problems.Count == 0)
        {
            var results = new List<ValidationResult>();
            Validator.TryValidateObject(input, new ValidationContext(input, context.Services, null), results, validateAllProperties: true);
            foreach (var result in results)
            {
                foreach (var name in result.MemberNames.DefaultIfEmpty(""))
                {
                    problems.TryAdd(name, result.ErrorMessage ?? "This value can't be used.");
                }
            }
        }

        return problems.Count > 0 ? (null, problems) : (await _run(rows, input, context), null);
    }
}

/// <summary>An input of an action's dialog.</summary>
internal sealed class ActionField
{
    public ActionField(PropertyInfo property)
    {
        Property = property;
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        var display = property.GetCustomAttribute<DisplayAttribute>();
        var format = property.GetCustomAttribute<DataTypeAttribute>()?.DataType;
        IsNullable = new NullabilityInfoContext().Create(property).WriteState == NullabilityState.Nullable;
        Label = ValueText.TitleOf(property);
        Help = display?.GetDescription();
        Placeholder = display?.GetPrompt();
        Options = type == typeof(bool) ? null : OptionList.Of(type);
        IsRequired = type != typeof(bool) && (property.IsDefined(typeof(RequiredAttribute)) || (property.PropertyType.IsValueType && Nullable.GetUnderlyingType(property.PropertyType) is null));
        Input = type == typeof(bool) ? "checkbox"
            : type == typeof(DateOnly) || format == DataType.Date ? "date"
            : type == typeof(DateTime) || type == typeof(DateTimeOffset) ? "datetime-local"
            : type == typeof(TimeOnly) ? "time"
            : ValueText.IsNumber(type) ? "number"
            : format switch
            {
                DataType.MultilineText => "textarea",
                DataType.Password => "password",
                DataType.EmailAddress => "email",
                DataType.PhoneNumber => "tel",
                DataType.Url => "url",
                _ => "text",
            };
        Step = Input == "number" && !ValueText.IsWhole(type) ? "any" : null;
        MaxLength = property.GetCustomAttribute<StringLengthAttribute>()?.MaximumLength ?? property.GetCustomAttribute<MaxLengthAttribute>()?.Length;
        if (Input == "number" && property.GetCustomAttribute<RangeAttribute>() is { } range)
        {
            Min = Convert.ToString(range.Minimum, CultureInfo.InvariantCulture);
            Max = Convert.ToString(range.Maximum, CultureInfo.InvariantCulture);
        }

        if (!type.IsValueType && type != typeof(string))
        {
            throw new InvalidOperationException($"The input \"{property.Name}\" of an action has the type {type.Name}, which has no input.");
        }
    }

    public PropertyInfo Property { get; }

    public string Name => Property.Name;

    public string Label { get; }

    public string Input { get; }

    public string? Help { get; }

    public string? Placeholder { get; }

    public string? Step { get; }

    public string? Min { get; }

    public string? Max { get; }

    public int? MaxLength { get; }

    public bool IsRequired { get; }

    public bool IsNullable { get; }

    public OptionList? Options { get; set; }
}
