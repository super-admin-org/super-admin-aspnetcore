using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Discovery;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Routes;

public sealed class IndexModel : SuperAdminPageModel
{
    private readonly RouteDiscoveryService _discovery;

    public IndexModel(RouteDiscoveryService discovery) => _discovery = discovery;

    [BindProperty(SupportsGet = true, Name = "all")]
    public bool All { get; set; }

    public IReadOnlyList<EndpointInfo> Endpoints { get; private set; } = Array.Empty<EndpointInfo>();

    public async Task OnGetAsync() => Endpoints = await _discovery.ListAsync(!All, HttpContext.RequestAborted);

    /// <summary>A permission for the endpoint, to fill in the form with.</summary>
    public PermissionSuggestion Guess(EndpointInfo endpoint) => _discovery.Suggest(endpoint);
}
