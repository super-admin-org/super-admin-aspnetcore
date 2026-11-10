using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Permissions;

public sealed class TestModel : SuperAdminPageModel
{
    private readonly IAccessService _access;
    private readonly SuperAdminQueries _queries;

    public TestModel(IAccessService access, SuperAdminQueries queries)
    {
        _access = access;
        _queries = queries;
    }

    [BindProperty(SupportsGet = true, Name = "method")]
    public string Method { get; set; } = "GET";

    [BindProperty(SupportsGet = true, Name = "path")]
    public string? Path { get; set; }

    [BindProperty(SupportsGet = true, Name = "userId")]
    public int? UserId { get; set; }

    public string NormalizedPath => PathNormalizer.Normalize(Path);
    public IReadOnlyList<CompiledRouteRule> Matches { get; private set; } = Array.Empty<CompiledRouteRule>();
    public IReadOnlyList<SaUser> Users { get; private set; } = Array.Empty<SaUser>();
    public bool? UserResult { get; private set; }

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        Users = await _queries.AllUsersAsync(ct);
        Method = RouteRuleParser.AllowedMethods.Contains(Method?.ToUpperInvariant()) ? Method!.ToUpperInvariant() : "GET";
        if (string.IsNullOrWhiteSpace(Path))
        {
            return;
        }

        var rules = await _access.GetRulesAsync(ct);
        Matches = rules.Match(Method, Path).ToList();

        if (UserId is int id && await _access.GetSnapshotAsync(id, ct) is { } snapshot)
        {
            UserResult = await _access.CanAccessUrlAsync(snapshot, Method, Path, ct);
        }
    }
}
