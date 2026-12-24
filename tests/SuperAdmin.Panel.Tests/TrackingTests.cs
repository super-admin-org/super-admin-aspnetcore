using System.Linq.Expressions;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using SuperAdmin.Panel.Internal;
using SuperAdmin.Rbac;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.History;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Panel.Tests;

/// <summary>What the change history keeps of the resources, and whose rows an admin reaches.</summary>
public abstract class TrackingTestsOn<TFactory> : IClassFixture<TFactory>
    where TFactory : ShopFactory
{
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 1, 2, 3, 4 };

    private readonly ShopFactory _app;

    protected TrackingTestsOn(TFactory app) => _app = app;

    private async Task<TResult> HistoryAsync<TResult>(Func<ChangeHistoryService, AccessSnapshot, Task<TResult>> run)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var admin = (await scope.ServiceProvider.GetRequiredService<IAccessService>().GetSnapshotAsync(1))!;
        return await run(scope.ServiceProvider.GetRequiredService<ChangeHistoryService>(), admin);
    }

    private Task<IReadOnlyList<SaChange>> LastAsync() => HistoryAsync(async (history, _) =>
    {
        var newest = (await history.ListAsync(new ChangeFilter())).Items.FirstOrDefault();
        return newest is null ? Array.Empty<SaChange>() : await history.GetRequestAsync(newest.Batch);
    });

    private Task<RollbackResult> UndoAsync(SaChange change, bool whole = false) =>
        HistoryAsync((history, admin) => history.RollBackAsync(admin, change.Id, whole));

    [ShopFact]
    public async Task Changes_from_the_list_an_action_and_a_delete_come_back()
    {
        var admin = await _app.AdminAsync();
        var id = await _app.ShopAsync(db => db.Products.Where(p => !p.Published && p.Tags.Any()).OrderBy(p => p.Id).Select(p => p.Id).FirstAsync());
        Task<Sample.Panel.Product?> Load() => _app.ShopAsync(db => db.Products.AsNoTracking().Include(p => p.Tags).Include(p => p.Variants).FirstOrDefaultAsync(p => p.Id == id));
        var before = (await Load())!;

        await admin.PostAsync("/admin/products", "/inline", ("ids", id.ToString()), ("column", "Name"), ("value", "Renamed product"));
        var change = Assert.Single(await LastAsync());
        Assert.Equal(("updated", id.ToString(), "admin"), (change.Action, change.SubjectId, change.UserName));
        Assert.True((await UndoAsync(change)).Done);
        Assert.Equal(before.Name, (await Load())!.Name);

        var (status, body) = await admin.PostAsync("/admin/products", "/actions/change-price", ("ids", id.ToString()), ("input.Percent", "50"));
        Assert.True(status == HttpStatusCode.OK, body.ToString());
        change = Assert.Single(await LastAsync());
        Assert.EndsWith("/actions/change-price", change.Path);
        await UndoAsync(change);
        Assert.Equal(before.Price, (await Load())!.Price);

        // The variants go with their product, by the cascade of the database.
        (status, body) = await admin.PostAsync("/admin/products", "/delete", ("ids", id.ToString()));
        Assert.True(status == HttpStatusCode.OK, body.ToString());
        Assert.Null(await Load());
        var deleted = await LastAsync();
        Assert.Equal(before.Variants.Count, deleted.Count(c => c.Action == "deleted") - 1 - deleted.Count(c => c.SubjectType.Contains("Prices")));
        await UndoAsync(deleted[0], whole: true);
        var after = (await Load())!;
        Assert.Equal((before.Name, before.Price, before.CreatedAt, before.ReleasedOn, before.Position), (after.Name, after.Price, after.CreatedAt, after.ReleasedOn, after.Position));
        Assert.Equal(before.Sizes, after.Sizes);
        Assert.Equal(before.Tags.Select(t => t.Id).Order(), after.Tags.Select(t => t.Id).Order());
        Assert.Equal(before.Variants.Select(v => v.Id).Order(), after.Variants.Select(v => v.Id).Order());
    }

    [ShopFact]
    public async Task The_page_of_a_change_links_to_the_row()
    {
        var admin = await _app.AdminAsync();
        await admin.PostAsync("/admin/products", "/inline", ("ids", "2"), ("column", "Stock"), ("value", "77"));
        var html = await admin.Client.GetStringAsync("/shop/admin/auth/history/details/" + (await LastAsync())[0].Id);
        Assert.Contains("href=\"/shop/admin/products/2\"", html);
        Assert.Contains("Products #2", html);
        Assert.Contains("77", html);
    }

    [ShopFact]
    public async Task A_replaced_file_comes_back_with_its_row()
    {
        await _app.LabAsync();
        var admin = await _app.AdminAsync();
        (string, string)[] form = { ("Title", "Photo"), ("Kind", "Text"), ("Amount", "1"), ("Year", "2026"), ("Active", "true") };
        var sent = await admin.SendAsync("/admin/lab/cards/create", form, ("Picture", "a.png", Png));
        Assert.True(sent.Status == HttpStatusCode.SeeOther, string.Join(" ", sent.Page.Problems));
        var created = await LastAsync();
        Assert.Contains(created, c => c.Action == "created");
        var first = await _app.InLabAsync(db => db.Cards.Select(c => new { c.Id, c.Picture }).SingleAsync());
        var file = Path.Combine(_app.Uploads, first.Picture!);
        Assert.True(File.Exists(file));

        sent = await admin.SendAsync($"/admin/lab/cards/{first.Id}/edit", form, ("Picture", "b.png", Png.Append((byte)9).ToArray()));
        Assert.Equal(HttpStatusCode.SeeOther, sent.Status);
        Assert.False(File.Exists(file));
        var changes = await LastAsync();
        Assert.Equal(new[] { "updated", "file" }, changes.Select(c => c.Action));
        Assert.Single(Directory.GetFiles(_app.Trash));

        // The file comes back with the value, also when only the value is asked for.
        var result = await UndoAsync(changes[0]);
        Assert.True(result.Done);
        Assert.Equal(first.Picture, await _app.InLabAsync(db => db.Cards.Select(c => c.Picture).SingleAsync()));
        Assert.Equal(Png, await File.ReadAllBytesAsync(file));
        Assert.Empty(Directory.GetFiles(_app.Trash));

        // Pruning empties the trash of what it deletes.
        await admin.SendAsync($"/admin/lab/cards/{first.Id}/edit", form.Append(("Picture.remove", "1")));
        Assert.Single(Directory.GetFiles(_app.Trash));
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync();
            var old = DateTime.UtcNow.AddDays(-9);
            await db.Changes.Where(c => c.Action == "file").ExecuteUpdateAsync(s => s.SetProperty(c => c.CreatedAt, old));
        }

        await HistoryAsync((history, _) => history.PruneAsync(5));
        Assert.Empty(Directory.GetFiles(_app.Trash));
    }

    /// <summary>A leader above a member, both with every right on the tickets, and a stranger.</summary>
    private async Task<(int Leader, int Member, int Stranger, string Name)> TeamAsync()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var name = "t" + Guid.NewGuid().ToString("N")[..6];
        var permission = await services.GetRequiredService<PermissionAdminService>().CreateAsync(AccessSnapshot.System, new PermissionInput
        {
            Name = name, Slug = name, Routes = { new RouteInput { Methods = "", Pattern = "/admin/lab/*" } },
        });
        var role = await services.GetRequiredService<RoleAdminService>().CreateAsync(AccessSnapshot.System, new RoleInput { Name = name, Slug = name, Level = 1, PermissionIds = { permission.Id } });
        async Task<int> Add(string suffix, int? parent) => (await services.GetRequiredService<UserAdminService>().CreateAsync(AccessSnapshot.System, new UserInput
        {
            UserName = name + suffix, DisplayName = suffix, Password = "Limited#12345", RoleIds = { role.Id }, ParentId = parent,
        })).Id;
        var leader = await Add("l", null);
        return (leader, await Add("m", leader), await Add("s", null), name);
    }

    [ShopFact]
    public async Task An_admin_reaches_only_their_rows_and_those_of_the_users_below()
    {
        await _app.LabAsync();
        var (leader, member, stranger, name) = await TeamAsync();
        await _app.InLabAsync(async db =>
        {
            foreach (var (title, owner) in new (string, int?)[] { ("leader", leader), ("member", member), ("stranger", stranger), ("nobody", null) })
            {
                db.Add(new Ticket { Title = title, OwnerId = owner });
                await db.SaveChangesAsync();
            }

            return 0;
        });
        const string list = "/admin/lab/tickets";
        Assert.Equal(4, (await (await _app.AdminAsync()).ListAsync(list)).Keys.Count);
        var lead = await _app.BrowserAsync(name + "l", "Limited#12345");
        Assert.Equal(new[] { "leader", "member" }, (await lead.ListAsync(list)).Column("Title").Order());
        var user = await _app.BrowserAsync(name + "m", "Limited#12345");
        Assert.Equal(new[] { "member" }, (await user.ListAsync(list)).Column("Title"));
        Assert.Equal("1", (await user.PostAsync(list, "/actions/mine")).Body.GetProperty("dialog").GetString());

        // Not by its number either: detail, edit, export, change, action, delete.
        Assert.Equal(HttpStatusCode.NotFound, (await user.Client.GetAsync(list + "/1")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.Client.GetAsync(list + "/1/edit")).StatusCode);
        Assert.DoesNotContain("leader", await user.Client.GetStringAsync(list + "/export?ids=1"));
        foreach (var path in new[] { "/inline", "/actions/shout", "/delete" })
        {
            var (status, _) = await user.PostAsync(list, path, ("ids", "1"), ("column", "Title"), ("value", "x"));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        }

        Assert.Equal(4, await _app.InLabAsync(db => db.Tickets.CountAsync()));
        Assert.Equal(HttpStatusCode.OK, (await lead.PostAsync(list, "/actions/shout", ("ids", "2"))).Status);
        Assert.Equal("MEMBER", await _app.InLabAsync(db => db.Tickets.Where(t => t.Id == 2).Select(t => t.Title).SingleAsync()));

        // A new row belongs to its creator. Nobody gives a row away, or takes its owner.
        Assert.Equal(HttpStatusCode.SeeOther, (await user.SendAsync(list + "/create", new[] { ("Title", "new"), ("OwnerId", "") })).Status);
        Assert.Equal(member, await _app.InLabAsync(db => db.Tickets.Where(t => t.Title == "new").Select(t => t.OwnerId).SingleAsync()));
        Assert.Equal(HttpStatusCode.SeeOther, (await lead.SendAsync(list + "/create", new[] { ("Title", "for member"), ("OwnerId", member.ToString()) })).Status);
        const string denied = "You may only give rows to yourself or to the users below you.";
        foreach (var other in new[] { leader.ToString(), "" })
        {
            var sent = await user.SendAsync(list + "/2/edit", new[] { ("Title", "given"), ("OwnerId", other) });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, sent.Status);
            Assert.Contains(denied, WebUtility.HtmlDecode(sent.Page.Html));
            Assert.Equal(denied, (await user.PostAsync(list, "/inline", ("ids", "2"), ("column", "OwnerId"), ("value", other))).Body.GetProperty("message").GetString());
        }

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await user.SendAsync(list + "/create", new[] { ("Title", "x"), ("OwnerId", leader.ToString()) })).Status);
        Assert.Equal(member, await _app.InLabAsync(db => db.Tickets.Where(t => t.Id == 2).Select(t => t.OwnerId).SingleAsync()));
    }

    [ShopFact]
    public async Task A_tree_keeps_the_parents_that_the_admin_does_not_see_and_leaves_no_history()
    {
        await _app.LabAsync();
        var (leader, member, _, name) = await TeamAsync();
        await _app.InLabAsync(async db =>
        {
            var top = new Ticket { Title = "top", OwnerId = leader, Position = 1 };
            db.Add(top);
            await db.SaveChangesAsync();
            db.AddRange(new Ticket { Title = "a", OwnerId = member, ParentId = top.Id, Position = 1 }, new Ticket { Title = "b", OwnerId = member, ParentId = top.Id, Position = 2 });
            return await db.SaveChangesAsync();
        });
        var before = (await LastAsync()).FirstOrDefault()?.Id;
        var user = await _app.BrowserAsync(name + "m", "Limited#12345");
        var page = await user.ListAsync("/admin/lab/ticket-tree");
        Assert.DoesNotContain("top", page.Html[page.Html.IndexOf("data-sa-tree-root", StringComparison.Ordinal)..page.Html.IndexOf("</main>", StringComparison.Ordinal)]);
        var ids = await _app.InLabAsync(db => db.Tickets.Where(t => t.ParentId != null).OrderByDescending(t => t.Title).Select(t => t.Id).ToListAsync());
        var token = page.Token;
        await user.PostWithTokenAsync("/admin/lab/ticket-tree/tree", token, ("order", JsonSerializer.Serialize(ids.Select(id => new { id }))));
        var rows = await _app.InLabAsync(db => db.Tickets.AsNoTracking().Where(t => t.OwnerId == member).OrderBy(t => t.Position).ToListAsync());
        Assert.Equal(new[] { "b", "a" }, rows.Select(r => r.Title));
        Assert.All(rows, r => Assert.NotNull(r.ParentId));
        Assert.Equal(before, (await LastAsync()).FirstOrDefault()?.Id);
    }
}

public sealed class TrackingTests(ShopFactory app) : TrackingTestsOn<ShopFactory>(app);

[NeedsServer("SA_TEST_POSTGRES")]
public sealed class PostgresTrackingTests(PostgresShopFactory app) : TrackingTestsOn<PostgresShopFactory>(app);

#if !NO_MYSQL_ORACLE
[NeedsServer("SA_TEST_MYSQL")]
public sealed class MySqlTrackingTests(MySqlShopFactory app) : TrackingTestsOn<MySqlShopFactory>(app);
#endif

/// <summary>The owner of a resource is checked when its description is read.</summary>
public sealed class OwnerSetupTests
{
    private static readonly IEntityType Entity =
        new LabDbContext(new DbContextOptionsBuilder<LabDbContext>().UseSqlite("Data Source=:memory:").Options).Model.FindEntityType(typeof(Item))!;

    public static TheoryData<Expression<Func<Item, object?>>> Wrong => new()
    {
        i => i.Code,
        i => i.Weight,
        i => i.Parent!.Rank,
        i => i.Rank + 1,
    };

    [Theory]
    [MemberData(nameof(Wrong))]
    public void A_property_that_holds_no_user_is_refused(Expression<Func<Item, object?>> owner)
    {
        var error = Assert.ThrowsAny<Exception>(() => new RowOwner<Item>(Entity, owner));
        Assert.Contains("can't be the owner of a row", error.Message);
        _ = new RowOwner<Item>(Entity, i => i.ParentId);
    }
}
