using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using SuperAdmin.Panel.Internal;
using SuperAdmin.Rbac;

namespace SuperAdmin.Panel;

/// <summary>
/// Adds pages, menu items and permissions to the panel. Install one with <c>builder.Services.AddSuperAdminExtension(...)</c>,
/// then run <c>superadmin extensions --import</c> or press Import on the page Extensions, which adds its menu items and permissions.
/// <code>
/// public sealed class Backups : IPanelExtension
/// {
///     public string Name => "backups";
///
///     public void Register(PanelExtensionBuilder panel)
///     {
///         panel.Describe("Backups", "Lists the backups of the database.");
///         panel.Menu("Backups", "icon-archive", "backups");
///         panel.Permission("Backups", "ext.backups", "backups", "backups/*");
///         panel.Get("backups", async context => await PanelResponse.ShowAsync(context, "Backups", new Text("No backups yet.")), "Backups");
///     }
/// }
/// </code>
/// </summary>
public interface IPanelExtension
{
    /// <summary>Lowercase letters, digits and dashes, such as <c>log-viewer</c>. Two extensions can't have the same name.</summary>
    string Name { get; }

    /// <summary>Adds the services of the extension, such as a hosted service. Runs once, when the application adds the extension.</summary>
    void ConfigureServices(IServiceCollection services)
    {
    }

    /// <summary>Adds what the extension has to the panel. A mistake, such as a permission without a slug, stops the application at startup.</summary>
    void Register(PanelExtensionBuilder panel);
}

/// <summary>Collects what an <see cref="IPanelExtension"/> adds to the panel. Paths are below the panel's, such as <c>logs</c> for <c>/admin/logs</c>.</summary>
public sealed partial class PanelExtensionBuilder
{
    private static readonly string[] HttpMethods = { "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS" };

    private readonly SuperAdminPanelOptions _options;

    internal PanelExtensionBuilder(SuperAdminPanelOptions options, string name)
    {
        _options = options;
        Name = name;
        Title = ValueText.Words(name.Replace('-', '_'));
    }

    /// <summary>The name of the extension.</summary>
    public string Name { get; }

    internal string Title { get; private set; }

    internal string? Description { get; private set; }

    internal List<ExtensionMenuItem> MenuItems { get; } = new();

    internal List<ExtensionPermission> Permissions { get; } = new();

    internal List<ExtensionRoute> Routes { get; } = new();

    internal List<Action<IEndpointRouteBuilder, string>> RawEndpoints { get; } = new();

    internal List<string> Stylesheets { get; } = new();

    internal List<string> Scripts { get; } = new();

    internal Dictionary<string, PageManual> Manuals { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The title and the description on the page Extensions.</summary>
    public PanelExtensionBuilder Describe(string title, string? description = null)
    {
        Title = string.IsNullOrWhiteSpace(title) ? throw new ArgumentException("The title of an extension can't be empty.", nameof(title)) : title.Trim();
        Description = description;
        return this;
    }

    /// <summary>Adds the pages of an entity, as <c>panel.Resource&lt;T&gt;(...)</c> does, and a menu item for its list.</summary>
    public PanelExtensionBuilder Resource<TResource>(string slug, string? title = null, string icon = "icon-file-alt")
        where TResource : PanelResource
    {
        _options.Resource<TResource>(slug, title);
        var added = _options.Resources[^1];
        MenuItems.Add(new ExtensionMenuItem(added.Title, icon, added.Slug, null, false));
        return this;
    }

    /// <summary>Adds a page of widgets, as <c>panel.Page(...)</c> does, and a menu item for it.</summary>
    public PanelExtensionBuilder Page(string slug, string? title, Func<PanelContext, Task<PanelWidget?>> content, string icon = "icon-file-alt")
    {
        _options.Page(slug, title, content);
        var added = _options.Pages[^1];
        MenuItems.Add(new ExtensionMenuItem(added.Title, icon, added.Slug, null, false));
        return this;
    }

    /// <summary>Adds a menu item that opens a page of the panel, such as <c>logs</c>.</summary>
    public PanelExtensionBuilder Menu(string title, string icon, string path)
    {
        MenuItems.Add(new ExtensionMenuItem(title, icon, Path(path), null, false));
        return this;
    }

    /// <summary>
    /// Adds a menu item without a page, which opens the items that <see cref="SubMenu"/> adds below it:
    /// <code>
    /// panel.MenuGroup("Helpers", "icon-cogs");
    /// panel.SubMenu("Helpers", "Database terminal", "icon-database", "helpers/database");
    /// </code>
    /// </summary>
    public PanelExtensionBuilder MenuGroup(string title, string icon)
    {
        MenuItems.Add(new ExtensionMenuItem(title, icon, null, null, true));
        return this;
    }

    /// <summary>Adds a menu item below the <see cref="MenuGroup"/> with the title <paramref name="group"/>.</summary>
    public PanelExtensionBuilder SubMenu(string group, string title, string icon, string path)
    {
        MenuItems.Add(new ExtensionMenuItem(title, icon, Path(path), group, false));
        return this;
    }

    /// <summary>
    /// Adds a permission that allows the paths, which are below the panel's: <c>logs</c>, <c>logs/*</c>, <c>logs/{file}</c>.
    /// A path may start with the methods that it allows, as in <c>GET logs/*</c> or <c>GET,POST:logs/*</c>. Admins need a
    /// permission for every page, so a page without one is open only to those who may open everything.
    /// </summary>
    public PanelExtensionBuilder Permission(string name, string slug, params string[] paths)
    {
        var rules = new List<(string Methods, string Path)>();
        foreach (var rule in paths ?? Array.Empty<string>())
        {
            var match = RulePattern().Match(rule?.Trim() ?? "");
            if (!match.Success)
            {
                throw new ArgumentException($"The permission \"{slug}\" has the path \"{rule}\". Write a path below the panel's, such as logs/*, maybe after methods: GET logs/*.", nameof(paths));
            }

            var methods = match.Groups["methods"].Value.ToUpperInvariant();
            if (methods.Split(',', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(m => !HttpMethods.Contains(m)) is { } wrong)
            {
                throw new ArgumentException($"The permission \"{slug}\" has \"{wrong}\", which isn't an HTTP method.", nameof(paths));
            }

            rules.Add((methods, match.Groups["path"].Value.Trim('/')));
        }

        Permissions.Add(new ExtensionPermission(name, slug, rules));
        return this;
    }

    /// <summary>
    /// Answers <c>GET</c> requests at a path below the panel's, such as <c>logs/{file}</c>, for admins with a permission for it.
    /// With a <paramref name="title"/> the path is a page: the Routes page names it, and <c>superadmin menu</c> may give it a menu item.
    /// </summary>
    public PanelExtensionBuilder Get(string path, Func<PanelContext, Task> handle, string? title = null)
    {
        Routes.Add(new ExtensionRoute("GET", Path(path), handle ?? throw new ArgumentNullException(nameof(handle)), title));
        return this;
    }

    /// <summary>Answers <c>POST</c> requests, such as a form of a page. The guard checks the antiforgery token first.</summary>
    public PanelExtensionBuilder Post(string path, Func<PanelContext, Task> handle)
    {
        Routes.Add(new ExtensionRoute("POST", Path(path), handle ?? throw new ArgumentNullException(nameof(handle)), null));
        return this;
    }

    /// <summary>Maps endpoints of your own. The second argument is the panel's path, such as <c>/admin</c>. Protect them yourself.</summary>
    public PanelExtensionBuilder Endpoints(Action<IEndpointRouteBuilder, string> map)
    {
        RawEndpoints.Add(map ?? throw new ArgumentNullException(nameof(map)));
        return this;
    }

    /// <summary>Loads a stylesheet on every page of the panel: <c>~/_content/MyExtension/style.css</c> or an https:// link.</summary>
    public PanelExtensionBuilder Stylesheet(string href)
    {
        Stylesheets.Add(string.IsNullOrWhiteSpace(href) ? throw new ArgumentException("The stylesheet has no address.", nameof(href)) : href.Trim());
        return this;
    }

    /// <summary>Loads a script at the end of every page of the panel, the same way as <see cref="Stylesheet"/>.</summary>
    public PanelExtensionBuilder Script(string src)
    {
        Scripts.Add(string.IsNullOrWhiteSpace(src) ? throw new ArgumentException("The script has no address.", nameof(src)) : src.Trim());
        return this;
    }

    /// <summary>The user manual of a page of the extension, by its path below the panel's, such as <c>logs</c> or <c>logs/{file}</c>.</summary>
    public PanelExtensionBuilder Manual(string path, PageManual manual)
    {
        Manuals[Path(path)] = manual ?? throw new ArgumentNullException(nameof(manual));
        return this;
    }

    private string Path(string path)
    {
        var trimmed = (path ?? "").Trim().Trim('/');
        if (!PathPattern().IsMatch(trimmed))
        {
            throw new ArgumentException($"The extension \"{Name}\" uses the path \"{path}\". Write a path below the panel's, such as logs or logs/{{file}}.", nameof(path));
        }

        return trimmed;
    }

    [GeneratedRegex(@"^((?<methods>[A-Za-z]+(,[A-Za-z]+)*)(\s+|:))?(?<path>/?[a-zA-Z0-9{}*\-_./]+)$")]
    private static partial Regex RulePattern();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9\-_.]*(/([a-z0-9\-_.]+|\{[a-zA-Z]+\}))*$")]
    private static partial Regex PathPattern();
}

internal sealed record ExtensionMenuItem(string Title, string Icon, string? Path, string? Group, bool IsGroup);

internal sealed record ExtensionPermission(string Name, string Slug, IReadOnlyList<(string Methods, string Path)> Rules);

internal sealed record ExtensionRoute(string Method, string Path, Func<PanelContext, Task> Handle, string? Title);

/// <summary>Answers for the pages of extensions and of your own endpoints: a page in the panel's layout, or a redirect with a message.</summary>
public static class PanelResponse
{
    /// <summary>
    /// Shows markup in the panel's layout, under a title, with buttons beside the title in <c>actions</c>. Encode what comes from
    /// users or files with <see cref="Encode"/>.
    /// </summary>
    public static Task ShowAsync(PanelContext context, string title, string html, string? description = null, string? actions = null) =>
        ViewText.ShowAsync(context.Http, PageView.View, new PageView { Title = title, Description = description, Actions = actions, Html = html });

    /// <summary>Shows widgets in the panel's layout, under a title.</summary>
    public static async Task ShowAsync(PanelContext context, string title, PanelWidget content, string? description = null, string? actions = null) =>
        await ShowAsync(context, title, await PanelWidget.HtmlAsync(content, context), description, actions);

    /// <summary>
    /// Goes to a page of the panel (see <see cref="PanelContext.Url"/>) and shows the message there, green, or red with
    /// <paramref name="isError"/>. After a form, so a reload does not send it twice.
    /// </summary>
    public static void Redirect(PanelContext context, string path, string? message = null, bool isError = false)
    {
        if (message is not null)
        {
            var flash = context.Get<ITempDataDictionaryFactory>().GetTempData(context.Http);
            flash[isError ? PanelGuard.FlashError : PanelGuard.FlashSuccess] = message;
            flash.Save();
        }

        context.Http.Response.StatusCode = StatusCodes.Status303SeeOther;
        context.Http.Response.Headers.Location = context.Url(path);
    }

    /// <summary>Answers 404 with a short text.</summary>
    public static Task NotFoundAsync(PanelContext context, string message = "Not found.") => PanelGuard.NotFoundAsync(context, message);

    /// <summary>Encodes text for HTML.</summary>
    public static string Encode(string? text) => ValueText.Encode(text);
}
