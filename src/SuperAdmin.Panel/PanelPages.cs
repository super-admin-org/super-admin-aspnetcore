using System.Text.Json;
using SuperAdmin.Panel.Internal;

namespace SuperAdmin.Panel;

/// <summary>
/// A page with a form that saves no row: it hands the values to your code, for example to send a message or start a job.
/// <code>
/// panel.FormPage("announce", "Announcement", new FormPage&lt;Announcement&gt;
/// {
///     Form = form => { form.Text(a => a.Subject).Required(); form.Textarea(a => a.Body).Required(); },
///     Handle = async (context, announcement) => { await context.Get&lt;IMailer&gt;().SendAsync(announcement); return "Sent."; },
///     Confirm = "Send this announcement to every user?",
/// });
/// </code>
/// The form takes the inputs of a resource form, except files, relationships, HasMany, Rows, Embeds and Unique, which need a row.
/// </summary>
/// <typeparam name="T">A class of your own that holds the values. It needs a public constructor without parameters.</typeparam>
public sealed class FormPage<T>
    where T : class, new()
{
    /// <summary>The text under the title.</summary>
    public string? Description { get; init; }

    /// <summary>Describes the form.</summary>
    public required Action<Form<T>> Form { get; init; }

    /// <summary>
    /// Runs when the values have no problem. It returns the message that the page shows, or null for "Done.".
    /// Throw a <see cref="PanelRefusedException"/> to keep the values on the page and show the admin why.
    /// </summary>
    public required Func<PanelContext, T, Task<string?>> Handle { get; init; }

    /// <summary>The values that the form starts with. Without it, the form starts with the values of <c>Default(...)</c>.</summary>
    public Func<PanelContext, Task<T>>? Fill { get; init; }

    /// <summary>The text of the button. Default "Submit".</summary>
    public string Submit { get; init; } = "Submit";

    /// <summary>A question that the browser asks before it sends the form, such as "Send this to every user?".</summary>
    public string? Confirm { get; init; }
}

/// <summary>
/// A form in steps: each step has a form of its own, and the last one hands all values to your code.
/// <code>
/// panel.Steps("invite", "Invite a user", steps =>
/// {
///     steps.Step&lt;Person&gt;("person", "Who", form => { form.Text(p => p.Name).Required(); form.Email(p => p.Email).Required(); });
///     steps.Step&lt;Access&gt;("access", "Access", form => form.Select(a => a.Role).Options(...));
///     steps.Done(async (context, values) =>
///     {
///         var person = values.Get&lt;Person&gt;("person");
///         var access = values.Get&lt;Access&gt;("access");
///         // ...
///         return $"{person.Name} is invited.";
///     });
/// });
/// </code>
/// The values of the steps so far travel in the page, signed and encrypted for the signed-in admin.
/// </summary>
public sealed class PanelSteps
{
    internal List<IPanelStep> Items { get; } = new();

    internal Func<PanelContext, StepValues, Task<string?>>? Finish { get; private set; }

    /// <summary>The text under the title.</summary>
    public string? Description { get; set; }

    /// <summary>The text of the button of the last step. Default "Finish".</summary>
    public string FinishText { get; set; } = "Finish";

    /// <summary>A question that the browser asks before it sends the last step.</summary>
    public string? Confirm { get; set; }

    /// <summary>Adds a step.</summary>
    /// <param name="key">Its name for <see cref="StepValues.Get{T}"/>: letters, digits, dashes and underscores.</param>
    /// <param name="title">Its name for the admin.</param>
    /// <param name="build">Describes its form.</param>
    public PanelSteps Step<T>(string key, string title, Action<Form<T>> build)
        where T : class, new()
    {
        if (string.IsNullOrEmpty(key) || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            throw new ArgumentException($"The key of the step \"{title}\" must have letters, digits, dashes and underscores.", nameof(key));
        }

        if (Items.Any(s => s.Key == key))
        {
            throw new ArgumentException($"Two steps have the key \"{key}\".", nameof(key));
        }

        ArgumentNullException.ThrowIfNull(build);
        Items.Add(new PanelStep<T>(key, title ?? key, build));
        return this;
    }

    /// <summary>
    /// Runs when the admin finishes the last step. It returns the message that the page shows, or null for "Done.".
    /// Throw a <see cref="PanelRefusedException"/> to stay on the last step and show the admin why.
    /// </summary>
    public PanelSteps Done(Func<PanelContext, StepValues, Task<string?>> done)
    {
        Finish = done ?? throw new ArgumentNullException(nameof(done));
        return this;
    }
}

/// <summary>The values of the steps, by the keys of the steps.</summary>
public sealed class StepValues
{
    private readonly IReadOnlyDictionary<string, object> _values;

    internal StepValues(IReadOnlyDictionary<string, object> values) => _values = values;

    /// <summary>The values of a step.</summary>
    public T Get<T>(string key)
        where T : class => _values.TryGetValue(key, out var value)
        ? value as T ?? throw new InvalidOperationException($"The step \"{key}\" holds a {value.GetType().Name}, not a {typeof(T).Name}.")
        : throw new KeyNotFoundException($"There is no step \"{key}\".");
}

/// <summary>The content of the top bar, beside the menu button and beside the user menu.</summary>
public sealed class PanelNavbar
{
    /// <summary>Content beside the menu button.</summary>
    public List<PanelWidget> Left { get; } = new();

    /// <summary>Content beside the user menu.</summary>
    public List<PanelWidget> Right { get; } = new();
}

/// <summary>A step of <see cref="PanelSteps"/>, without its type.</summary>
internal interface IPanelStep
{
    string Key { get; }

    string Title { get; }

    /// <summary>Builds and checks the form.</summary>
    void Complete();

    Task<string> HtmlAsync(object? values, FormRequest request);

    /// <summary>The values that the request sent. Problems go to the request.</summary>
    Task<object> ReadAsync(object? before, FormRequest request);

    string Write(object values);

    object? Read(string json);
}

internal sealed class PanelStep<T>(string key, string title, Action<Form<T>> build) : IPanelStep
    where T : class, new()
{
    private FormEngine<T>? _engine;

    public string Key { get; } = key;

    public string Title { get; } = title;

    private FormEngine<T> Engine => _engine ?? throw new InvalidOperationException("The step is not complete.");

    public void Complete() => _engine = PageForms.Build(build, $"The step \"{Title}\"");

    public Task<string> HtmlAsync(object? values, FormRequest request) => Engine.HtmlAsync(values as T ?? New(), request, "");

    public async Task<object> ReadAsync(object? before, FormRequest request)
    {
        var row = before as T ?? New();
        await Engine.ReadAsync(row, request, "");
        return row;
    }

    public string Write(object values) => JsonSerializer.Serialize((T)values);

    public object? Read(string json) => JsonSerializer.Deserialize<T>(json);

    private T New()
    {
        var row = new T();
        Engine.ApplyDefaults(row);
        return row;
    }
}
