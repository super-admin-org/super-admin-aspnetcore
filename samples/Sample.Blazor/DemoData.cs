using Microsoft.EntityFrameworkCore;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Management;

namespace Sample.Blazor;

/// <summary>
/// Sample-only seed: an "Analyst" role that may open the app home and the reports page (not orders),
/// a demo user, and a "Blazor app" menu group. In a real app you create these in the admin panel.
/// </summary>
public static class DemoData
{
    public static async Task EnsureAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        if (await sp.GetRequiredService<SuperAdminDbContext>().Roles.AnyAsync(r => r.Slug == "analyst"))
        {
            return;
        }

        var actor = AccessSnapshot.System;
        var permissions = sp.GetRequiredService<PermissionAdminService>();
        var home = await permissions.CreateAsync(actor, new PermissionInput
        {
            Name = "App home", Slug = "app.home", GroupName = "Blazor app",
            Routes = { new RouteInput { Methods = "GET", Pattern = "/admin/app" } },
        });
        var reports = await permissions.CreateAsync(actor, new PermissionInput
        {
            Name = "View reports", Slug = "reports.view", GroupName = "Blazor app",
            Routes = { new RouteInput { Methods = "GET", Pattern = "/admin/reports" } },
        });
        await permissions.CreateAsync(actor, new PermissionInput
        {
            Name = "Export reports", Slug = "reports.export", GroupName = "Blazor app",
        });
        await permissions.CreateAsync(actor, new PermissionInput
        {
            Name = "View orders", Slug = "orders.view", GroupName = "Blazor app",
            Routes = { new RouteInput { Methods = "GET", Pattern = "/admin/orders" } },
        });

        var analyst = await sp.GetRequiredService<RoleAdminService>().CreateAsync(actor, new RoleInput
        {
            Name = "Analyst", Slug = "analyst", Description = "Reads reports in the Blazor app.",
            PermissionIds = { home.Id, reports.Id },
        });

        await sp.GetRequiredService<UserAdminService>().CreateAsync(actor, new UserInput
        {
            UserName = "analyst", DisplayName = "Demo Analyst", Password = "Analyst#12345",
            RoleIds = { analyst.Id },
            Attributes = new() { ["employeeId"] = "E-1001" },
        });

        var menu = sp.GetRequiredService<MenuAdminService>();
        var group = await menu.CreateAsync(actor, new MenuInput { Title = "Blazor app", Icon = "icon-chart-bar", SortOrder = 50 });
        await menu.CreateAsync(actor, new MenuInput { ParentId = group.Id, Title = "App home", Icon = "icon-home", Url = "/admin/app" });
        await menu.CreateAsync(actor, new MenuInput { ParentId = group.Id, Title = "Reports", Icon = "icon-file-alt", Url = "/admin/reports" });
        await menu.CreateAsync(actor, new MenuInput { ParentId = group.Id, Title = "Orders", Icon = "icon-list", Url = "/admin/orders" });
    }
}
