using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.UI.Pages;

public sealed class IndexModel : SuperAdminPageModel
{
    private readonly SuperAdminQueries _queries;

    public IndexModel(SuperAdminQueries queries) => _queries = queries;

    public AccessSnapshot Me { get; private set; } = AccessSnapshot.System;
    public DashboardStats Stats { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        Me = await GetActorAsync();
        Stats = await _queries.GetDashboardAsync(HttpContext.RequestAborted);
    }
}
