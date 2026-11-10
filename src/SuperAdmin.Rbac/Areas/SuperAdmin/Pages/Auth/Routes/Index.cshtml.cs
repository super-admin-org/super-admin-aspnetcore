using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Discovery;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Routes;

public sealed class IndexModel : SuperAdminPageModel
{
    private readonly RouteDiscoveryService _discovery;
    private readonly SuperAdminOptions _options;

    public IndexModel(RouteDiscoveryService discovery, Microsoft.Extensions.Options.IOptions<SuperAdminOptions> options)
    {
        _discovery = discovery;
        _options = options.Value;
    }

    [BindProperty(SupportsGet = true, Name = "all")]
    public bool All { get; set; }

    public IReadOnlyList<EndpointInfo> Endpoints { get; private set; } = Array.Empty<EndpointInfo>();

    public async Task OnGetAsync() => Endpoints = await _discovery.ListAsync(!All, HttpContext.RequestAborted);

    /// <summary>Suggests a slug like <c>posts.edit</c> from <c>/admin/posts/{id}/edit</c>.</summary>
    public (string Slug, string Name, string Group) Guess(EndpointInfo endpoint)
    {
        var prefix = _options.RoutePrefix.Trim('/');
        var segments = endpoint.Pattern.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(s => !s.Contains('{') && s != "*")
            .ToList();
        if (segments.Count > 0 && segments[0].Equals(prefix, StringComparison.OrdinalIgnoreCase))
        {
            segments.RemoveAt(0);
        }

        if (segments.Count == 0)
        {
            return ("dashboard", "Dashboard", "General");
        }

        var resource = segments[0].ToLowerInvariant();
        var action = segments.Count > 1
            ? string.Join(".", segments.Skip(1)).ToLowerInvariant()
            : endpoint.HasParameters ? "view" : endpoint.Methods.Contains("POST") ? "create" : "list";
        var group = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(resource.Replace('-', ' '));
        var name = CultureInfo.InvariantCulture.TextInfo.ToTitleCase((action + " " + resource).Replace('.', ' ').Replace('-', ' '));
        return ($"{resource}.{action}", name, group);
    }
}
