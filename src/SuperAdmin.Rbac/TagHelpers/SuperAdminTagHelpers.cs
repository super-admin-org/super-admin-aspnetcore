using Microsoft.AspNetCore.Razor.TagHelpers;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Menu;

namespace SuperAdmin.Rbac.TagHelpers;

/// <summary>
/// Renders its content only if the admin user passes every given check.
/// <code>&lt;sa-can permission="posts.delete"&gt;...&lt;/sa-can&gt;</code>
/// <code>&lt;sa-can roles="editor,author"&gt;...&lt;/sa-can&gt;</code>
/// <code>&lt;sa-can url="/admin/reports"&gt;...&lt;/sa-can&gt;</code>
/// </summary>
[HtmlTargetElement("sa-can")]
public sealed class SaCanTagHelper : TagHelper
{
    private readonly ICurrentAdmin _admin;

    public SaCanTagHelper(ICurrentAdmin admin) => _admin = admin;

    /// <summary>Permission slug the user must hold.</summary>
    public string? Permission { get; set; }

    /// <summary>Comma-separated role slugs; the user needs at least one.</summary>
    public string? Roles { get; set; }

    /// <summary>App path the user must be allowed to call.</summary>
    public string? Url { get; set; }

    /// <summary>HTTP method used with <see cref="Url"/>. Default GET.</summary>
    public string Method { get; set; } = "GET";

    /// <summary>Invert the result: render only when the user does NOT pass.</summary>
    public bool Not { get; set; }

    public override async Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
    {
        output.TagName = null;
        var allowed = await _admin.GetAsync() is not null;

        if (allowed && !string.IsNullOrWhiteSpace(Permission))
        {
            allowed = await _admin.CanAsync(Permission);
        }

        if (allowed && !string.IsNullOrWhiteSpace(Roles))
        {
            allowed = await _admin.IsInRoleAsync(Roles.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        }

        if (allowed && !string.IsNullOrWhiteSpace(Url))
        {
            allowed = await _admin.CanAccessUrlAsync(Url, Method);
        }

        if (allowed == Not)
        {
            output.SuppressOutput();
        }
    }
}

/// <summary>
/// Removes an <c>&lt;a&gt;</c> element when the admin user may not GET its <c>href</c>.
/// <code>&lt;a href="/admin/reports" sa-hide-if-denied&gt;Reports&lt;/a&gt;</code>
/// </summary>
[HtmlTargetElement("a", Attributes = AttributeName)]
public sealed class SaHideIfDeniedTagHelper : TagHelper
{
    private const string AttributeName = "sa-hide-if-denied";
    private readonly ICurrentAdmin _admin;

    public SaHideIfDeniedTagHelper(ICurrentAdmin admin) => _admin = admin;

    // Run after the built-in anchor tag helper so asp-page / asp-action hrefs are already generated.
    public override int Order => 1000;

    public override async Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
    {
        output.Attributes.RemoveAll(AttributeName);
        var href = output.Attributes["href"]?.Value?.ToString();
        if (string.IsNullOrWhiteSpace(href) || MenuNode.IsExternalUrl(href) || href.StartsWith('#'))
        {
            return;
        }

        var path = href.Split('?', '#')[0];
        if (path.StartsWith("~/", StringComparison.Ordinal))
        {
            path = path[1..];
        }

        if (!await _admin.CanAccessUrlAsync(path))
        {
            output.SuppressOutput();
        }
    }
}
