using System.Net;
using Microsoft.EntityFrameworkCore;
using Sample.Panel;

namespace SuperAdmin.Panel.Tests;

/// <summary>Changes from the list. Each test has rows of its own, and the tests of one class run one after another.</summary>
public abstract class ChangeTestsOn<TFactory> : IClassFixture<TFactory>
    where TFactory : ShopFactory
{
    private const string Lab = "/admin/lab/items";
    private const string Products = "/admin/products";
    private const HttpStatusCode Refused = HttpStatusCode.UnprocessableEntity;

    private readonly ShopFactory _app;

    protected ChangeTestsOn(TFactory app) => _app = app;

    private static Item[] Three() => new[]
    {
        new Item { Code = "a", Rank = 10, Weight = 1.5, Note = "first note" },
        new Item { Code = "b", Rank = 20, Weight = 2, Level = Level.High, Approved = true },
        new Item { Code = "c", Rank = 30, Weight = 3, DoneAt = new DateTime(2026, 5, 6, 7, 8, 0, DateTimeKind.Utc) },
    };

    [ShopFact]
    public async Task Looks_of_the_lab()
    {
        var items = await _app.LabAsync(Three()
            .Append(new Item { Code = "d", Rank = 40, ParentId = 1, Url = "javascript:alert(1)", Markup = "<em>good</em>", Note = "<b>bad</b>" })
            .Append(new Item { Code = "gone", IsRemoved = true }).ToArray());
        var page = await (await _app.AdminAsync()).ListAsync(Lab);
        Assert.Equal(new[] { "a", "b", "c", "d" }, page.Column("Code"));
        Assert.Equal("a", page.Column("Parent.Code")[3]);
        Assert.Equal("", page.Column("Parent.Code")[0]);
        Assert.Contains("<em>good</em>", page.Cells("Markup")[3]);
        Assert.Contains("&lt;b&gt;ba", page.Cells("Note")[3]);
        Assert.Contains("first…", page.Cells("Note")[0]);
        Assert.Contains("href=\"#\"", page.Cells("Url")[3]);
        Assert.StartsWith("••••••", page.Column("ApiKey")[0]);
        Assert.Contains("Very high", page.Column("Level")[1]);
        Assert.Equal("1 children", page.Column("Family")[0]);
        Assert.Contains("<li>4</li>", page.Cells("Family")[0]);
        Assert.Contains("nobody &lt;yet&gt;", page.Cells("ChangedBy")[0]);
        Assert.Contains("<b>6.5 kg</b>", page.Html);
        Assert.Contains("Below &amp; beyond", page.Html);
        Assert.Contains($"href=\"https://example.com/{items[0].Id}\"", page.Html);
        Assert.Contains("href=\"/admin/lab/new\"", page.Html);
        Assert.Contains("sa-grid-fixed-head", page.Html);
        Assert.DoesNotContain("aria-label=\"Pages\"", page.Html);
    }

    [ShopTheory]
    [InlineData("f.Code=B", "b")]
    [InlineData("f.Note=NOTE", "a")]
    [InlineData("f.Approved=true", "a,c")]
    [InlineData("f.Level=High", "a,c")]
    [InlineData("f.Weight=1.5", "b,c")]
    [InlineData("f.Rank=20", "a")]
    [InlineData("f.Due=2026-03-01", "a,b,c")]
    [InlineData("f.Due=2026-03-02", "")]
    [InlineData("f.DoneAt=5", "c")]
    [InlineData("f.DoneAt=13", "")]
    [InlineData("f.Opens=09:00", "a,b,c")]
    [InlineData("f.Parent.Code=a", "")]
    [InlineData("sort=-Family", "c,b,a")]
    public async Task Filters(string query, string codes)
    {
        await _app.LabAsync(Three());
        var page = await (await _app.AdminAsync()).ListAsync(Lab + "?" + query);
        Assert.Equal(codes, string.Join(',', page.Column("Code")));
    }

    [ShopFact]
    public async Task A_cell_saves_and_the_whole_row_comes_back()
    {
        var items = await _app.LabAsync(Three());
        var id = items[0].Id.ToString();
        var browser = await _app.AdminAsync();
        foreach (var (column, value, shown) in new[]
                 {
                     ("Code", " new ", "new"), ("Note", "", ""), ("Level", "High", "Very high"), ("Approved", "false", "No"), ("Weight", "2.25", "2.25 kg"),
                     ("Due", "2026-07-08T10:30", "2026-07-08 10:30"), ("Opens", "23:15", "23:15"),
                 })
        {
            var (status, body) = await browser.PostAsync(Lab, "/inline", ("ids", id), ("column", column), ("value", value));
            Assert.True(status == HttpStatusCode.OK, $"{column}: {body}");
            Assert.Contains(shown, body.GetProperty("cells").GetProperty(column).GetString());
            Assert.Contains("<i>admin", body.GetProperty("cells").GetProperty("ChangedBy").GetString());
        }

        var (_, checkboxes) = await browser.PostAsync(Lab, "/inline", ("ids", id), ("column", "Scores"), ("value", "2"), ("value", "1"));
        Assert.Contains("One", checkboxes.GetProperty("cells").GetProperty("Scores").GetString());

        var saved = (await _app.ItemsAsync())[0];
        Assert.Equal(("new", null, Level.High, false, 2.25), (saved.Code, saved.Note, saved.Level, saved.Approved, saved.Weight));
        Assert.Equal(new DateTime(2026, 7, 8, 10, 30, 0), saved.Due);
        Assert.Equal(new TimeOnly(23, 15), saved.Opens);
        Assert.Equal(new[] { 2, 1 }, saved.Scores);

        await browser.PostAsync(Lab, "/inline", ("ids", id), ("column", "Scores"), ("value", ""));
        await browser.PostAsync(Lab, "/inline", ("ids", id), ("column", "Approved"), ("value", ""));
        saved = (await _app.ItemsAsync())[0];
        Assert.Empty(saved.Scores);
        Assert.Null(saved.Approved);
    }

    [ShopTheory]
    [InlineData("Code", "012345678901234567890", "20")]
    [InlineData("Code", "forbidden", "This code is forbidden.")]
    [InlineData("Code", "b", "in use already")]
    [InlineData("Weight", "heavy", "Enter a number.")]
    [InlineData("Weight", "", "Enter a value.")]
    [InlineData("Level", "3", "Choose one of the options.")]
    [InlineData("Level", "Middle", "Choose one of the options.")]
    [InlineData("Scores", "9", "Choose one of the options.")]
    [InlineData("Due", "soon", "Enter a date.")]
    [InlineData("ApiKey", "x", "can't be changed in the list")]
    [InlineData("Id", "7", "can't be changed in the list")]
    public async Task A_wrong_value_is_refused(string column, string value, string problem)
    {
        var items = await _app.LabAsync(Three());
        var (status, body) = await (await _app.AdminAsync()).PostAsync(Lab, "/inline", ("ids", items[0].Id.ToString()), ("column", column), ("value", value));
        Assert.Equal(Refused, status);
        Assert.Contains(problem, body.GetProperty("message").GetString());
        var saved = (await _app.ItemsAsync())[0];
        Assert.Equal(("a", 1.5, Level.Low, null), (saved.Code, saved.Weight, saved.Level, saved.ChangedBy));
    }

    [ShopFact]
    public async Task Rows_outside_the_query_of_the_grid_cannot_be_touched()
    {
        var items = await _app.LabAsync(
            new Item { Code = "seen", Rank = 1 }, new Item { Code = "admin-only", Rank = 2 }, new Item { Code = "removed", Rank = 3, IsRemoved = true });
        var clerk = await _app.LimitedAsync("* /admin/lab/items".Replace("*", "GET,POST"), "GET,POST /admin/lab/items/*");
        var page = await clerk.ListAsync(Lab);
        Assert.Equal(new[] { "seen" }, page.Column("Code"));
        foreach (var hidden in items.Skip(1).Select(i => i.Id.ToString()))
        {
            foreach (var path in new[] { "/delete", "/order", "/actions/open", "/inline" })
            {
                var (status, body) = await clerk.PostWithTokenAsync(Lab + path, page.Token, ("ids", hidden), ("column", "Code"), ("value", "x"));
                Assert.Equal(Refused, status);
                Assert.Contains("does not exist any more", body.GetProperty("message").GetString());
            }
        }

        Assert.DoesNotContain("admin-only", await clerk.Client.GetStringAsync(Lab + "/export?format=csv&ids=" + items[1].Id));
        Assert.Equal(new[] { "seen", "admin-only", "removed" }, (await _app.ItemsAsync()).Select(i => i.Code));
    }

    [ShopFact]
    public async Task Delete_uses_the_resources_own_way()
    {
        var items = await _app.LabAsync(Three());
        var browser = await _app.AdminAsync();
        var (status, _) = await browser.PostAsync(Lab, "/delete", ("ids", items[0].Id.ToString()), ("ids", items[2].Id.ToString()));
        Assert.Equal(HttpStatusCode.OK, status);
        var page = await browser.ListAsync(Lab);
        Assert.Equal(new[] { "b" }, page.Column("Code"));
        Assert.Contains("2 rows deleted.", page.Html);
        Assert.DoesNotContain("2 rows deleted.", (await browser.ListAsync(Lab)).Html); // once
        Assert.Equal(3, (await _app.ItemsAsync()).Count);

        Assert.Equal(Refused, (await browser.PostAsync(Lab, "/delete")).Status);
        Assert.Equal(Refused, (await browser.PostAsync(Lab, "/delete", ("ids", "1,2"))).Status);
        Assert.Equal(Refused, (await browser.PostAsync(Lab, "/delete", ("ids", "'; DROP"))).Status);
    }

    [ShopFact]
    public async Task Order_gives_the_rows_of_the_page_their_numbers_in_the_new_order()
    {
        var items = await _app.LabAsync(Three().Append(new Item { Code = "d", Rank = 40 }).ToArray());
        var browser = await _app.AdminAsync();
        var (status, _) = await browser.PostAsync(Lab, "/order", items.Take(3).Reverse().Select(i => ("ids", i.Id.ToString())).ToArray());
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(new short[] { 30, 20, 10, 40 }, (await _app.ItemsAsync()).Select(i => i.Rank));
        Assert.Equal(new[] { "c", "b", "a", "d" }, (await browser.ListAsync(Lab)).Column("Code"));
    }

    [ShopFact]
    public async Task Order_numbers_the_list_when_rows_share_a_number()
    {
        // As after adding the column: every row has 0. The key decides until the admin saves an order.
        var items = await _app.LabAsync("abcde".Select(c => new Item { Code = c.ToString() }).ToArray());
        var browser = await _app.AdminAsync();
        await browser.PostAsync(Lab, "/order", ("ids", items[2].Id.ToString()), ("ids", items[1].Id.ToString()));
        Assert.Equal(new[] { "a", "c", "b", "d", "e" }, (await browser.ListAsync(Lab)).Column("Code"));
        Assert.Equal(new short[] { 1, 3, 2, 4, 5 }, (await _app.ItemsAsync()).Select(i => i.Rank));
    }

    [ShopFact]
    public async Task Arrows_swap_two_rows()
    {
        var items = await _app.LabAsync(Three());
        var browser = await _app.AdminAsync();
        var (status, _) = await browser.PostAsync("/admin/arrows", "/inline", ("ids", items[2].Id.ToString()), ("column", "Rank"), ("value", "up"));
        Assert.Equal(HttpStatusCode.OK, status);
        var page = await browser.ListAsync("/admin/arrows");
        Assert.Equal(new[] { "a", "c", "b" }, page.Column("Code"));
        Assert.Contains("data-sa-move=\"up\"", page.Html);
        var (first, body) = await browser.PostAsync("/admin/arrows", "/inline", ("ids", items[0].Id.ToString()), ("column", "Rank"), ("value", "up"));
        Assert.Equal(Refused, first);
        Assert.Equal("This row is the first.", body.GetProperty("message").GetString());
    }

    [ShopFact]
    public async Task What_a_grid_leaves_out_has_no_url()
    {
        await _app.LabAsync(Three());
        var browser = await _app.AdminAsync();
        var page = await browser.ListAsync("/admin/arrows");
        Assert.DoesNotContain("data-sa-delete", page.Html);
        Assert.DoesNotContain("title=\"Columns\"", page.Html);
        // The detail page owns GET /admin/arrows/{id}, so a POST there is a method that the path doesn't take.
        Assert.Contains((await browser.PostWithTokenAsync("/admin/arrows/delete", page.Token, ("ids", "1"))).Status, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.Equal(HttpStatusCode.NotFound, (await browser.Client.GetAsync("/admin/arrows/export")).StatusCode);
    }

    [ShopFact]
    public async Task Default_columns_leave_out_secrets()
    {
        await _app.LabAsync(Three());
        var page = await (await _app.AdminAsync()).ListAsync("/admin/plain?sort=-Weight");
        Assert.Contains("Code", page.Headings);
        Assert.Contains("Changed by", page.Headings);
        Assert.DoesNotContain(page.Headings, h => h.Contains("key", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("c", page.Column("Code")[0]);
        Assert.Contains(">Plain</h1>", page.Html.Replace("\n", "").Replace("  ", ""));
    }

    [ShopFact]
    public async Task Actions()
    {
        var items = await _app.LabAsync(Three());
        var browser = await _app.AdminAsync();
        var (_, open) = await browser.PostAsync(Lab, "/actions/open", ("ids", items[1].Id.ToString()));
        Assert.Equal("/admin/lab/items?q=b", open.GetProperty("url").GetString());
        Assert.Contains("Opened.", (await browser.ListAsync(Lab)).Html);

        var (refused, why) = await browser.PostAsync(Lab, "/actions/refuse", ("ids", items[1].Id.ToString()));
        Assert.Equal((Refused, "Not today."), (refused, why.GetProperty("message").GetString()));
        Assert.Equal(Refused, (await browser.PostAsync(Lab, "/actions/refuse")).Status);

        var (_, done) = await browser.PostAsync(Lab, "/actions/import", ("input.Kind", "b"), ("input.Level", "Low"), ("input.Text", ""), ("input.Dry", "true"));
        Assert.Equal("b/Low/null/True/admin", done.GetProperty("dialog").GetString());

        var (status, wrong) = await browser.PostAsync(Lab, "/actions/import", ("input.Kind", "z"), ("input.Level", "Top"), ("input.Text", "a@b.c"));
        Assert.Equal(Refused, status);
        Assert.Equal("Choose one of the options.", wrong.GetProperty("problems").GetProperty("Kind").GetString());
        Assert.Equal("Choose one of the options.", wrong.GetProperty("problems").GetProperty("Level").GetString());
        var (_, notes) = await browser.PostAsync(Lab, "/actions/import", ("input.Kind", ""), ("input.Level", "Low"), ("input.Text", "nobody"));
        Assert.Contains("required", notes.GetProperty("problems").GetProperty("Kind").GetString());
        Assert.Contains("e-mail", notes.GetProperty("problems").GetProperty("Text").GetString());
    }

    [ShopFact]
    public async Task Rules_of_the_shop()
    {
        var browser = await _app.AdminAsync();
        var free = (await browser.ListAsync(Products + "?q=SA-1007")).Keys[0];
        var (status, body) = await browser.PostAsync(Products, "/actions/publish", ("ids", free));
        Assert.Equal((Refused, "Set a price first."), (status, body.GetProperty("message").GetString()));

        var published = (await browser.ListAsync(Products + "?q=SA-1002")).Keys[0];
        Assert.Contains("not possible", (await browser.PostAsync(Products, "/actions/publish", ("ids", published))).Body.GetProperty("message").GetString());
        Assert.Contains("can't be deleted", (await browser.PostAsync(Products, "/delete", ("ids", published))).Body.GetProperty("message").GetString());
        Assert.Contains("needs a price", (await browser.PostAsync(Products, "/inline", ("ids", published), ("column", "Price"), ("value", "0"))).Body.GetProperty("message").GetString());
        Assert.Contains("between 0 and 100000", (await browser.PostAsync(Products, "/inline", ("ids", published), ("column", "Price"), ("value", "-1"))).Body.GetProperty("message").GetString());

        // A switch of a group names its field, and no other field gets through.
        await browser.PostAsync(Products, "/inline", ("ids", free), ("column", "Flags"), ("field", "Featured"), ("value", "true"));
        await browser.PostAsync(Products, "/inline", ("ids", free), ("column", "CategoryId"), ("value", ""));
        var saved = await _app.ShopAsync(shop => shop.Products.FirstAsync(p => p.Sku == "SA-1007"));
        Assert.Equal((true, null), (saved.Featured, saved.CategoryId));

        var category = await _app.ShopAsync(shop => shop.Categories.FirstAsync());
        var (kept, reason) = await browser.PostAsync("/admin/categories", "/delete", ("ids", category.Id.ToString()));
        Assert.Equal(Refused, kept);
        Assert.Contains("other data still refers", reason.GetProperty("message").GetString());
    }

    [ShopFact]
    public async Task A_row_with_a_two_part_key_changes_and_goes()
    {
        var browser = await _app.AdminAsync();
        var key = (await browser.ListAsync("/admin/prices")).Keys.First(k => k.EndsWith(",BDT", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync("/admin/prices", "/inline", ("ids", key), ("column", "Amount"), ("value", "12.34"))).Status);
        Assert.Equal(1, await _app.ShopAsync(shop => shop.Prices.CountAsync(p => p.Amount == 12.34m)));
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync("/admin/prices", "/delete", ("ids", key))).Status);
        Assert.Equal(5, await _app.ShopAsync(shop => shop.Prices.CountAsync()));
    }
}

public sealed class ChangeTests(ShopFactory app) : ChangeTestsOn<ShopFactory>(app);

[NeedsServer("SA_TEST_POSTGRES")]
public sealed class PostgresChangeTests(PostgresShopFactory app) : ChangeTestsOn<PostgresShopFactory>(app);

#if !NO_MYSQL_ORACLE
[NeedsServer("SA_TEST_MYSQL")]
public sealed class MySqlChangeTests(MySqlShopFactory app) : ChangeTestsOn<MySqlShopFactory>(app);
#endif
