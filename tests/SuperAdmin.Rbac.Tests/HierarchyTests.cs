using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Management;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.Tests;

public sealed class HierarchyTests
{
    /// <summary>boss (level 50, manages users) above lead (level 20) above worker (level 10, posts). "peer" is beside the boss.</summary>
    private sealed class Office : IAsyncDisposable
    {
        public TestServices T { get; } = new();
        public SaUser Boss { get; private set; } = null!;
        public SaUser Lead { get; private set; } = null!;
        public SaUser Worker { get; private set; } = null!;
        public SaUser Peer { get; private set; } = null!;
        public SaRole BossRole { get; private set; } = null!;
        public SaRole LeadRole { get; private set; } = null!;
        public SaRole WorkerRole { get; private set; } = null!;
        public SaPermission Users { get; private set; } = null!;
        public SaPermission Posts { get; private set; } = null!;
        public UserAdminService UserAdmin => T.Provider.CreateScope().ServiceProvider.GetRequiredService<UserAdminService>();
        public RoleAdminService RoleAdmin => T.Provider.CreateScope().ServiceProvider.GetRequiredService<RoleAdminService>();
        public PermissionAdminService PermissionAdmin => T.Provider.CreateScope().ServiceProvider.GetRequiredService<PermissionAdminService>();
        public IPanelSettings Settings => T.Provider.GetRequiredService<IPanelSettings>();

        public static async Task<Office> OpenAsync()
        {
            var o = new Office();
            await o.T.InitializeAsync();
            var system = AccessSnapshot.System;
            o.Users = await o.PermissionAdmin.CreateAsync(system, new PermissionInput { Name = "Staff", Slug = "staff", Routes = { new RouteInput { Methods = "", Pattern = "/admin/auth/users*" } } });
            o.Posts = await o.PermissionAdmin.CreateAsync(system, new PermissionInput { Name = "Posts", Slug = "posts", Routes = { new RouteInput { Methods = "GET", Pattern = "/admin/posts" } } });
            o.BossRole = await o.RoleAdmin.CreateAsync(system, new RoleInput { Name = "Boss", Slug = "boss", Level = 50, PermissionIds = { o.Users.Id } });
            o.LeadRole = await o.RoleAdmin.CreateAsync(system, new RoleInput { Name = "Lead", Slug = "lead", Level = 20 });
            o.WorkerRole = await o.RoleAdmin.CreateAsync(system, new RoleInput { Name = "Worker", Slug = "worker", Level = 10, PermissionIds = { o.Posts.Id } });
            o.Boss = await o.AddAsync("boss", null, o.BossRole);
            o.Lead = await o.AddAsync("lead", o.Boss, o.LeadRole);
            o.Worker = await o.AddAsync("worker", o.Lead, o.WorkerRole);
            o.Peer = await o.AddAsync("peer", null, o.WorkerRole);
            return o;
        }

        private Task<SaUser> AddAsync(string name, SaUser? parent, SaRole role) => UserAdmin.CreateAsync(AccessSnapshot.System, new UserInput
        {
            UserName = name, DisplayName = name, Password = "Worker#12345", ParentId = parent?.Id, RoleIds = { role.Id },
        });

        public async Task<AccessSnapshot> AsAsync(SaUser user) => (await T.Provider.GetRequiredService<IAccessService>().GetSnapshotAsync(user.Id))!;

        public async Task<UserInput> InputAsync(SaUser user)
        {
            var now = (await UserAdmin.GetAsync(user.Id))!;
            return new UserInput
            {
                UserName = now.UserName, DisplayName = now.DisplayName, IsActive = now.IsActive,
                RoleIds = now.Roles.Select(r => r.RoleId).ToList(), PermissionIds = now.Permissions.Select(p => p.PermissionId).ToList(),
            };
        }

        public ValueTask DisposeAsync() => T.DisposeAsync();
    }

    private static async Task<string> RefusedAsync(Func<Task> action) => (await Assert.ThrowsAsync<SuperAdminValidationException>(action)).Message;

    [Fact]
    public async Task Permissions_and_rows_flow_up_and_never_down()
    {
        await using var o = await Office.OpenAsync();
        var (boss, lead, worker) = (await o.AsAsync(o.Boss), await o.AsAsync(o.Lead), await o.AsAsync(o.Worker));
        Assert.Contains("posts", boss.PermissionSlugs.ToList());
        Assert.Contains("posts", lead.PermissionSlugs.ToList());
        Assert.DoesNotContain("staff", lead.PermissionSlugs.ToList());
        Assert.Equal(new[] { "posts" }, worker.PermissionSlugs);
        Assert.DoesNotContain("worker", boss.RoleSlugs.ToList()); // a role is not inherited, only what it may do
        Assert.Equal(new[] { o.Boss.Id, o.Lead.Id, o.Worker.Id }.Order(), boss.RowOwnerIds!.Order());
        Assert.Equal(new[] { o.Worker.Id }, worker.RowOwnerIds!);
        Assert.Equal((50, 20, 10), (boss.Level, lead.Level, worker.Level));

        // The top user is an administrator: every row, and the role never flows anywhere.
        Assert.Null((await o.AsAsync(new SaUser { Id = 1 })).RowOwnerIds);

        await o.Settings.SaveHierarchyAsync(AccessSnapshot.System, new HierarchyInput { InheritPermissions = false, InheritRows = false });
        boss = await o.AsAsync(o.Boss);
        Assert.Equal(new[] { "staff" }, boss.PermissionSlugs);
        Assert.Equal(new[] { o.Boss.Id }, boss.RowOwnerIds!);

        // A user's own switch wins over the panel's.
        var input = await o.InputAsync(o.Lead);
        input.Switches = new UserSwitches { InheritPermissions = true };
        await o.UserAdmin.UpdateAsync(AccessSnapshot.System, o.Lead.Id, input);
        Assert.Contains("posts", (await o.AsAsync(o.Lead)).PermissionSlugs.ToList());

        await o.Settings.SaveHierarchyAsync(AccessSnapshot.System, new HierarchyInput { Enabled = false });
        Assert.Null((await o.AsAsync(o.Worker)).RowOwnerIds);
        Assert.Empty((await o.AsAsync(o.Lead)).PermissionSlugs);
    }

    [Fact]
    public async Task A_super_administrator_below_gives_nothing_away()
    {
        await using var o = await Office.OpenAsync();
        await using (var db = await o.T.Provider.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync())
        {
            var super = await db.Roles.Where(r => r.IsSuperAdmin).Select(r => r.Id).FirstAsync();
            await o.UserAdmin.CreateAsync(AccessSnapshot.System, new UserInput { UserName = "root2", DisplayName = "R", Password = "Worker#12345", ParentId = o.Worker.Id, RoleIds = { super } });
        }

        var worker = await o.AsAsync(o.Worker);
        Assert.False(worker.IsSuperAdmin);
        Assert.False(worker.HasWildcard);
        Assert.Equal(new[] { "posts" }, worker.PermissionSlugs);
    }

    [Fact]
    public async Task An_admin_manages_only_the_users_below()
    {
        await using var o = await Office.OpenAsync();
        var boss = await o.AsAsync(o.Boss);
        Assert.Equal(new[] { "boss", "lead", "worker" }, (await o.UserAdmin.ListAsync(boss, null)).Items.Select(u => u.UserName));

        var denied = await RefusedAsync(async () => await o.UserAdmin.UpdateAsync(boss, o.Peer.Id, await o.InputAsync(o.Peer)));
        Assert.Equal("You may not change this user.", denied);
        Assert.Equal(denied, await RefusedAsync(() => o.UserAdmin.DeleteAsync(boss, o.Peer.Id)));
        Assert.Equal(denied, await RefusedAsync(() => o.UserAdmin.ForceLogoutAsync(boss, o.Peer.Id)));

        var lead = await o.InputAsync(o.Lead);
        lead.DisplayName = "Team lead";
        await o.UserAdmin.UpdateAsync(boss, o.Lead.Id, lead);
        Assert.Equal("Team lead", (await o.UserAdmin.GetAsync(o.Lead.Id))!.DisplayName);

        // With the list open to all, a higher level still protects.
        await o.Settings.SaveHierarchyAsync(AccessSnapshot.System, new HierarchyInput { LimitUsers = false });
        boss = await o.AsAsync(o.Boss);
        Assert.Contains((await o.UserAdmin.ListAsync(boss, null)).Items, u => u.UserName == "peer");
        await o.UserAdmin.UpdateAsync(boss, o.Peer.Id, await o.InputAsync(o.Peer));
        var leader = await o.AsAsync(o.Lead);
        Assert.Equal(denied, await RefusedAsync(async () => await o.UserAdmin.UpdateAsync(leader, o.Boss.Id, await o.InputAsync(o.Boss))));
    }

    [Fact]
    public async Task Nobody_gives_more_than_they_have()
    {
        await using var o = await Office.OpenAsync();
        var lead = await o.AsAsync(o.Lead);
        var input = await o.InputAsync(o.Worker);
        input.RoleIds.Add(o.BossRole.Id);
        await RefusedAsync(() => o.UserAdmin.UpdateAsync(lead, o.Worker.Id, input));
        input = await o.InputAsync(o.Worker);
        input.PermissionIds.Add(o.Users.Id);
        await RefusedAsync(() => o.UserAdmin.UpdateAsync(lead, o.Worker.Id, input));

        // Not to themselves either, not even what flows up to them.
        input = await o.InputAsync(o.Lead);
        input.PermissionIds.Add(o.Posts.Id);
        await RefusedAsync(() => o.UserAdmin.UpdateAsync(lead, o.Lead.Id, input));
        input = await o.InputAsync(o.Worker);
        input.Switches = new UserSwitches { InheritRows = true };
        Assert.Contains("Only super administrators", await RefusedAsync(() => o.UserAdmin.UpdateAsync(lead, o.Worker.Id, input)));

        const string role = "You may only create and change roles below your own level.";
        Assert.Equal(role, await RefusedAsync(() => o.RoleAdmin.CreateAsync(lead, new RoleInput { Name = "X", Slug = "x", Level = 20 })));
        Assert.Equal(role, await RefusedAsync(() => o.RoleAdmin.UpdateAsync(lead, o.BossRole.Id, new RoleInput { Name = "Boss", Slug = "boss", Level = 1 })));
        await o.RoleAdmin.CreateAsync(lead, new RoleInput { Name = "Helper", Slug = "helper", Level = 5, PermissionIds = { o.Posts.Id } });
        Assert.Contains("Only super administrators", await RefusedAsync(() =>
            o.PermissionAdmin.UpdateAsync(lead, o.Posts.Id, new PermissionInput { Name = "Posts", Slug = "posts", Routes = { new RouteInput { Methods = "", Pattern = "/*" } } })));
    }

    [Fact]
    public async Task The_tree_has_no_circles_and_closes_over_a_deleted_user()
    {
        await using var o = await Office.OpenAsync();
        var input = await o.InputAsync(o.Boss);
        input.ParentId = o.Worker.Id;
        Assert.Contains("below this user", await RefusedAsync(() => o.UserAdmin.UpdateAsync(AccessSnapshot.System, o.Boss.Id, input)));
        input = await o.InputAsync(o.Worker);
        input.ParentId = o.Peer.Id;
        Assert.Equal("You may only place users below yourself.", await RefusedAsync(async () => await o.UserAdmin.UpdateAsync(await o.AsAsync(o.Boss), o.Worker.Id, input)));

        var boss = await o.AsAsync(o.Boss);
        var made = await o.UserAdmin.CreateAsync(boss, new UserInput { UserName = "made", DisplayName = "Made", Password = "Worker#12345" });
        Assert.Equal(o.Boss.Id, made.ParentId);
        Assert.Equal(1, (await o.UserAdmin.GetAsync(o.Boss.Id))!.ParentId);

        await o.UserAdmin.DeleteAsync(boss, o.Lead.Id);
        Assert.Equal(o.Boss.Id, (await o.UserAdmin.GetAsync(o.Worker.Id))!.ParentId);
    }

    [Fact]
    public async Task A_database_from_before_starts_with_the_hierarchy_off()
    {
        await using var t = new TestServices();
        await t.InitializeAsync();
        await using (var db = await t.Provider.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync())
        {
            Assert.Equal("on", (await db.Settings.SingleAsync(s => s.Key == "panel.hierarchy")).Value);
            await db.Settings.Where(s => s.Key == "panel.hierarchy").ExecuteDeleteAsync();
        }

        await SuperAdminInitializer.InitializeAsync(t.Provider, CancellationToken.None);
        await t.Provider.GetRequiredService<Caching.IRbacCache>().InvalidateAsync();
        Assert.False((await t.Provider.GetRequiredService<IPanelSettings>().GetAsync()).Hierarchy.Enabled);
    }

    [Fact]
    public async Task Pages_show_the_switches_and_the_parent()
    {
        await using var app = new ConfiguredAppFactory(new Dictionary<string, string?>());
        var client = await app.LoginAsync("admin", "Admin#12345");
        var list = await client.GetStringAsync("/admin/auth/users");
        Assert.Contains("data-manual=\"hierarchy\"", list);

        await using var db = await app.Services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync();
        var editor = await db.Users.AsNoTracking().SingleAsync(u => u.UserName == "editor");
        var form = await client.GetStringAsync($"/admin/auth/users/edit/{editor.Id}");
        Assert.Contains("name=\"Input.ParentId\"", form);
        Assert.Contains("Inherited permissions", form);
        Assert.Contains("name=\"Input.Level\"", await client.GetStringAsync("/admin/auth/roles/edit"));

        var off = await client.PostAsync("/admin/auth/users?handler=Hierarchy", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Hierarchy.Enabled"] = "false", ["__RequestVerificationToken"] = SampleAppFactory.Token(list),
        }));
        Assert.Equal(HttpStatusCode.Redirect, off.StatusCode);
        Assert.False((await app.Services.GetRequiredService<IPanelSettings>().GetAsync()).Hierarchy.Enabled);
    }
}
