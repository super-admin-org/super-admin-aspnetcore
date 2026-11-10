using Microsoft.EntityFrameworkCore;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Management;

namespace Sample.Web;

/// <summary>
/// Sample-only seed: an "Editor" role that may list, edit and publish posts, a demo user,
/// and a "Content > Posts" menu item. In a real app you create these in the admin panel.
/// </summary>
public static class DemoData
{
    public static async Task EnsureAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<SuperAdminDbContext>();
        if (await db.Roles.AnyAsync(r => r.Slug == "editor"))
        {
            return;
        }

        var actor = AccessSnapshot.System;
        var permissions = sp.GetRequiredService<PermissionAdminService>();
        var roles = sp.GetRequiredService<RoleAdminService>();
        var users = sp.GetRequiredService<UserAdminService>();
        var menu = sp.GetRequiredService<MenuAdminService>();

        var list = await permissions.CreateAsync(actor, new PermissionInput
        {
            Name = "List posts", Slug = "posts.list", GroupName = "Posts",
            Routes = { new RouteInput { Methods = "GET", Pattern = "/admin/posts" } },
        });
        var edit = await permissions.CreateAsync(actor, new PermissionInput
        {
            Name = "Edit posts", Slug = "posts.edit", GroupName = "Posts",
            Routes = { new RouteInput { Methods = "GET,POST", Pattern = "/admin/posts/{id}/edit" } },
        });
        await permissions.CreateAsync(actor, new PermissionInput
        {
            Name = "Delete posts", Slug = "posts.delete", GroupName = "Posts",
            Routes = { new RouteInput { Methods = "POST", Pattern = "/admin/posts/{id}/delete" } },
        });
        var publish = await permissions.CreateAsync(actor, new PermissionInput
        {
            Name = "Publish posts", Slug = "posts.publish", GroupName = "Posts",
            Routes =
            {
                new RouteInput { Methods = "POST", Pattern = "/admin/posts/{id}/publish" },
                new RouteInput { Methods = "POST", Pattern = "/admin/api/posts/{id}/feature" },
            },
        });
        var dashboard = await db.Permissions.FirstAsync(p => p.Slug == "dashboard");

        var editor = await roles.CreateAsync(actor, new RoleInput
        {
            Name = "Editor", Slug = "editor", Description = "Writes and publishes posts.",
            PermissionIds = { dashboard.Id, list.Id, edit.Id, publish.Id },
        });

        await users.CreateAsync(actor, new UserInput
        {
            UserName = "editor", DisplayName = "Demo Editor", Password = "Editor#12345",
            RoleIds = { editor.Id },
        });

        var content = await menu.CreateAsync(actor, new MenuInput { Title = "Content", Icon = "icon-newspaper", SortOrder = 50 });
        await menu.CreateAsync(actor, new MenuInput { ParentId = content.Id, Title = "Posts", Icon = "icon-file-alt", Url = "/admin/posts" });
    }
}
