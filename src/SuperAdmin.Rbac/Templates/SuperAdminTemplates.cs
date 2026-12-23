using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace SuperAdmin.Rbac;

/// <summary>
/// A look of the panel that admins can pick on the Templates page. It is stylesheets and scripts loaded over the same pages,
/// after the package's own CSS and before <see cref="UiOptions.Stylesheets"/>, so it can be a single stylesheet that sets
/// the <c>--sa-*</c> variables.
/// </summary>
public sealed class SuperAdminTemplate
{
    /// <summary>Lowercase letters, digits and dashes, such as <c>ocean</c>. Stored when an admin picks the template.</summary>
    public string Name { get; set; } = "";

    /// <summary>The name on the Templates page. The <see cref="Name"/> when left empty.</summary>
    public string? Label { get; set; }

    /// <summary>One or two sentences on the Templates page.</summary>
    public string? Description { get; set; }

    /// <summary>
    /// Another template whose stylesheets and scripts load first, such as <c>tailwind-light</c>, so this one only changes
    /// what differs. Empty: the template starts from the package's own look (Bootstrap Classic).
    /// </summary>
    public string? Extends { get; set; }

    /// <summary>App-relative (<c>~/css/ocean.css</c>), root-relative or absolute URLs, loaded on every panel page.</summary>
    public List<string> Stylesheets { get; set; } = new();

    /// <summary>Scripts loaded at the end of every panel page, after the package's scripts. Same forms as <see cref="Stylesheets"/>.</summary>
    public List<string> Scripts { get; set; } = new();

    /// <summary>The colours of the small picture on the Templates page.</summary>
    public TemplateSwatches Swatches { get; set; } = new();

    /// <summary>The <see cref="Label"/>, or the <see cref="Name"/> without one.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Label) ? Name : Label.Trim();
}

/// <summary>Colours of a template's picture on the Templates page, as <c>#rgb</c> or <c>#rrggbb</c>.</summary>
public sealed class TemplateSwatches
{
    public string? Sidebar { get; set; }
    public string? Header { get; set; }
    public string? Background { get; set; }
    public string? Primary { get; set; }
}

/// <summary>The package's templates and the application's (<see cref="UiOptions.Templates"/>).</summary>
public sealed partial class SuperAdminTemplates
{
    /// <summary>The package's own look: a dark slate sidebar, a white top bar and flat white cards.</summary>
    public const string BootstrapClassic = "bootstrap-classic";

    /// <summary>Frosted cards, a dark navy sidebar and a soft gradient, like the Tailwind Light template of the PHP and Go packages.</summary>
    public const string TailwindLight = "tailwind-light";

    internal const string TailwindLightStylesheet = "~/" + SuperAdminAssets.Root + "templates/tailwind-light.css";

    private readonly Dictionary<string, SuperAdminTemplate> _byName;

    public SuperAdminTemplates(IOptions<SuperAdminOptions> options)
    {
        var ui = options.Value.UI;
        All = BuiltIn().Concat(ui.Templates).ToList();
        _byName = new Dictionary<string, SuperAdminTemplate>(StringComparer.OrdinalIgnoreCase);
        foreach (var template in All)
        {
            _byName.TryAdd(template.Name, template);
        }

        DefaultName = Find(ui.Template)?.Name ?? BootstrapClassic;
    }

    /// <summary>The package's templates first, then the application's.</summary>
    public IReadOnlyList<SuperAdminTemplate> All { get; }

    /// <summary>The template of <see cref="UiOptions.Template"/>: the one that applies until an admin picks another.</summary>
    public string DefaultName { get; }

    public SuperAdminTemplate? Find(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : _byName.GetValueOrDefault(name.Trim());

    /// <summary>The template with this name, or the default one when there is none (for example a template the application removed).</summary>
    public SuperAdminTemplate Resolve(string? name) => Find(name) ?? Find(DefaultName) ?? All[0];

    /// <summary>The templates that <paramref name="template"/> extends, the farthest first, then the template itself.</summary>
    public IReadOnlyList<SuperAdminTemplate> Lineage(SuperAdminTemplate template)
    {
        var chain = new List<SuperAdminTemplate>();
        for (var t = template; t is not null && !chain.Contains(t); t = Find(t.Extends))
        {
            chain.Insert(0, t);
        }

        return chain;
    }

    /// <summary>The stylesheets of the template and of the templates it extends, in the order they load.</summary>
    public IEnumerable<string> Stylesheets(SuperAdminTemplate template) => Lineage(template).SelectMany(t => Clean(t.Stylesheets));

    /// <summary>The scripts of the template and of the templates it extends, in the order they load.</summary>
    public IEnumerable<string> Scripts(SuperAdminTemplate template) => Lineage(template).SelectMany(t => Clean(t.Scripts));

    /// <summary>
    /// The value of <c>data-sa-template</c> on the &lt;html&gt; element of the Razor pages: the names of the lineage, so a stylesheet
    /// can match a template and those that extend it with <c>[data-sa-template~="tailwind-light"]</c>.
    /// </summary>
    public string Attribute(SuperAdminTemplate template) => string.Join(' ', Lineage(template).Select(t => t.Name));

    /// <summary>The <see cref="Attribute(SuperAdminTemplate)"/> of the template with this name, or of the default one.</summary>
    public string Attribute(string? name) => Attribute(Resolve(name));

    private static IEnumerable<string> Clean(IEnumerable<string> urls) =>
        urls.Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u.Trim());

    private static IEnumerable<SuperAdminTemplate> BuiltIn()
    {
        yield return new SuperAdminTemplate
        {
            Name = BootstrapClassic,
            Label = "Bootstrap Classic",
            Description = "The classic look of the PHP package: a dark slate sidebar, a white top bar, flat white cards and Bootstrap 5 colours.",
            Swatches = new() { Sidebar = "#263544", Header = "#ffffff", Background = "#ecf0f5", Primary = "#3a96ff" },
        };
        yield return new SuperAdminTemplate
        {
            Name = TailwindLight,
            Label = "Tailwind Light",
            Description = "Frosted white cards on a soft gradient, a dark navy sidebar and rounded controls, like the Tailwind Light template of the PHP and Go packages.",
            Stylesheets = { TailwindLightStylesheet },
            Swatches = new() { Sidebar = "#0f172a", Header = "#ffffff", Background = "#eef2ff", Primary = "#3b82f6" },
        };
    }

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex NamePattern();

    [GeneratedRegex("^#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})$")]
    private static partial Regex ColourPattern();

    /// <summary>What is wrong with <see cref="UiOptions.Template"/> and <see cref="UiOptions.Templates"/>, or null.</summary>
    internal static string? Problem(UiOptions ui)
    {
        var names = BuiltIn().Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var t in ui.Templates)
        {
            if (t is null)
            {
                return "SuperAdmin:UI:Templates has an empty entry.";
            }

            var name = t.Name ?? "";
            if (!NamePattern().IsMatch(name))
            {
                return $"SuperAdmin:UI:Templates: the name \"{name}\" must have lowercase letters, digits and dashes, such as ocean or dark-blue.";
            }

            if (!names.Add(name))
            {
                return $"SuperAdmin:UI:Templates: two templates are named \"{name}\" (bootstrap-classic and tailwind-light are the package's).";
            }

            foreach (var (part, colour) in new[] { ("Sidebar", t.Swatches?.Sidebar), ("Header", t.Swatches?.Header), ("Background", t.Swatches?.Background), ("Primary", t.Swatches?.Primary) })
            {
                if (!string.IsNullOrEmpty(colour) && !ColourPattern().IsMatch(colour))
                {
                    return $"SuperAdmin:UI:Templates: the template \"{name}\" has the colour \"{colour}\" for {part}; use #rgb or #rrggbb.";
                }
            }
        }

        foreach (var t in ui.Templates)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { t.Name };
            for (var parent = t.Extends?.Trim(); !string.IsNullOrEmpty(parent);)
            {
                if (!names.Contains(parent))
                {
                    return $"SuperAdmin:UI:Templates: the template \"{t.Name}\" extends \"{parent}\", which isn't a template.";
                }

                if (!seen.Add(parent))
                {
                    return $"SuperAdmin:UI:Templates: the template \"{t.Name}\" extends itself through \"{parent}\".";
                }

                parent = ui.Templates.FirstOrDefault(o => string.Equals(o.Name, parent, StringComparison.OrdinalIgnoreCase))?.Extends?.Trim();
            }
        }

        return names.Contains(ui.Template?.Trim() ?? "")
            ? null
            : $"SuperAdmin:UI:Template names the template \"{ui.Template}\", which isn't installed: use bootstrap-classic, tailwind-light or one of UI:Templates.";
    }
}

/// <summary>Stops the application at startup when the templates of the configuration are wrong.</summary>
internal sealed class TemplateOptionsValidator : IValidateOptions<SuperAdminOptions>
{
    public ValidateOptionsResult Validate(string? name, SuperAdminOptions options) =>
        SuperAdminTemplates.Problem(options.UI) is { } problem ? ValidateOptionsResult.Fail(problem) : ValidateOptionsResult.Success;
}
