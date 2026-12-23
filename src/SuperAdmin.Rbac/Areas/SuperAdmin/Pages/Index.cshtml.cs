using Microsoft.AspNetCore.Html;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.UI.Pages;

public sealed class IndexModel : SuperAdminPageModel
{
    private readonly SuperAdminQueries _queries;
    private readonly IEnumerable<ISuperAdminDashboard> _dashboards;

    public IndexModel(SuperAdminQueries queries, IEnumerable<ISuperAdminDashboard> dashboards)
    {
        _queries = queries;
        _dashboards = dashboards;
    }

    public AccessSnapshot Me { get; private set; } = AccessSnapshot.System;

    public DashboardStats Stats { get; private set; } = null!;

    /// <summary>The application's own dashboard, which replaces the cards. The last registered one that has content wins.</summary>
    public IHtmlContent? Dashboard { get; private set; }

    public async Task OnGetAsync()
    {
        Me = await GetActorAsync();
        foreach (var dashboard in _dashboards.Reverse())
        {
            if (await dashboard.RenderAsync(HttpContext) is { } content)
            {
                Dashboard = content;
                return;
            }
        }

        Stats = await _queries.GetDashboardAsync(HttpContext.RequestAborted);
    }
}
