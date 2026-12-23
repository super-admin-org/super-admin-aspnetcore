using System.Net;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SuperAdmin.Rbac.Authorization;

namespace SuperAdmin.Panel;

/// <summary>The request that a function of a resource runs for.</summary>
public sealed class PanelContext
{
    internal PanelContext(HttpContext http, AccessSnapshot user)
    {
        Http = http;
        User = user;
    }

    public HttpContext Http { get; }

    /// <summary>The signed-in admin user.</summary>
    public AccessSnapshot User { get; }

    public IServiceProvider Services => Http.RequestServices;

    /// <summary>Cancelled when the browser closes the request.</summary>
    public CancellationToken Cancelled => Http.RequestAborted;

    /// <summary>True on the create page, so a hook such as <c>SavingAsync</c> can tell a new row from a changed one.</summary>
    public bool IsNew { get; internal set; }

    /// <summary>
    /// A service of the request. The resource's DbContext is the same instance that loaded the rows, so
    /// <c>await context.Get&lt;ShopDbContext&gt;().SaveChangesAsync()</c> saves what an action changed on them.
    /// </summary>
    public TService Get<TService>()
        where TService : notnull => Services.GetRequiredService<TService>();

    /// <summary>
    /// The URL of a page of the panel, with the application's base path: <c>Url("logs")</c> is <c>/admin/logs</c>.
    /// </summary>
    public string Url(string path) =>
        (Http.Request.PathBase.Value ?? "") + Get<SuperAdminRequestClassifier>().Paths.Base.TrimEnd('/') + "/" + path.TrimStart('/');

    /// <summary>The hidden input with the antiforgery token, for a <c>&lt;form method="post"&gt;</c> of your own markup.</summary>
    public string AntiforgeryField()
    {
        var tokens = Get<IAntiforgery>().GetAndStoreTokens(Http);
        return $"<input type=\"hidden\" name=\"{WebUtility.HtmlEncode(tokens.FormFieldName)}\" value=\"{WebUtility.HtmlEncode(tokens.RequestToken)}\" />";
    }

    /// <summary>Whether the admin may open the page of the panel at the path (see <see cref="Url"/>) with the method.</summary>
    public Task<bool> CanAsync(string path, string method = "GET") =>
        Get<ICurrentAdmin>().CanAccessUrlAsync(Get<SuperAdminRequestClassifier>().Paths.Base.TrimEnd('/') + "/" + path.TrimStart('/'), method);
}

/// <summary>One choice of a menu, a set of checkboxes or a filter.</summary>
/// <param name="Value">The value, of the type of the field.</param>
/// <param name="Label">The text that the admin sees.</param>
public sealed record PanelOption(object? Value, string Label);

/// <summary>What the admin sees after an action.</summary>
public sealed class PanelResult
{
    private PanelResult()
    {
    }

    internal string? Message { get; private init; }

    internal string? Url { get; private init; }

    internal bool IsRefused { get; private init; }

    internal bool IsDialog { get; private init; }

    /// <summary>Loads the list again and shows the message above it.</summary>
    public static PanelResult Success(string message) => new() { Message = message };

    /// <summary>Shows why nothing happened. The page stays as it is.</summary>
    public static PanelResult Refuse(string message) => new() { Message = message, IsRefused = true };

    /// <summary>Shows the message in a dialog that stays until the admin closes it, then loads the list again.</summary>
    public static PanelResult Dialog(string message) => new() { Message = message, IsDialog = true };

    /// <summary>
    /// Opens another page, such as the page of a row that the action made. A URL that starts with <c>/</c> is inside the application.
    /// </summary>
    public static PanelResult Redirect(string url, string? message = null) => new() { Url = url, Message = message };
}

/// <summary>Throw it in a hook of a resource to stop the change and show the admin why.</summary>
public sealed class PanelRefusedException : Exception
{
    public PanelRefusedException(string message)
        : base(message)
    {
    }
}
