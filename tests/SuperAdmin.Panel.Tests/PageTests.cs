using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sample.Panel;
using SuperAdmin.Panel.Internal;
using SuperAdmin.Panel.Widgets;
using SuperAdmin.Rbac.Authorization;

namespace SuperAdmin.Panel.Tests;

/// <summary>Detail pages, trees, pages of widgets, form pages, steps, the home page and the top bar of the sample shop.</summary>
public abstract class PageTestsOn<TFactory> : IClassFixture<TFactory>
    where TFactory : ShopFactory
{
    private const string Categories = "/admin/categories";

    private readonly ShopFactory _app;

    protected PageTestsOn(TFactory app) => _app = app;

    // Detail pages

    [ShopFact]
    public async Task A_detail_page_shows_fields_relationships_content_and_buttons()
    {
        var browser = await _app.AdminAsync();
        var (id, books) = (await ProductAsync("Small book 1"), await IdAsync("Books"));
        var html = await PageAsync(browser, $"/admin/products/{id}");
        Assert.Contains("Small book 1", html);
        Assert.Contains("SA-1001", html);
        Assert.Contains("$5.50", html);
        Assert.Contains("data-manual=\"show-one\"", html);
        Assert.Contains($"href=\"/admin/categories/{books}\"", html);
        Assert.Contains("SA-1001-R", html);
        Assert.Contains("SA-1001-B", html);
        Assert.Contains($"href=\"/admin/products/{id}/edit\"", html);
        Assert.Contains("data-sa-delete data-sa-next=\"/admin/products\"", html);
        Assert.Contains($"href=\"/admin/products?f.CategoryId={books}\"", html);
        Assert.DoesNotContain("Out of stock", html);

        // Product 5 has no stock, so its content shows.
        Assert.Contains("Out of stock", await PageAsync(browser, $"/admin/products/{await ProductAsync("Travel book 5")}"));
    }

    [ShopFact]
    public async Task The_list_and_the_edit_page_link_to_the_detail_page()
    {
        var browser = await _app.AdminAsync();
        var list = await browser.ListAsync("/admin/products");
        var id = list.Keys[0];
        Assert.Contains($"href=\"/admin/products/{id}\"", list.Html);
        var form = await browser.FormAsync($"/admin/products/{id}/edit");
        Assert.Contains($"href=\"/admin/products/{id}\" data-manual=\"form-view\"", form.Html);
    }

    [ShopFact]
    public async Task A_table_of_a_detail_page_has_its_own_pages_and_order()
    {
        var browser = await _app.AdminAsync();
        var books = await IdAsync("Books");
        // Book 21 costs nothing and book 17 the most, so the sort puts them at the two ends.
        var first = await PageAsync(browser, $"{Categories}/{books}?products.sort=Price");
        Assert.Contains("<span class=\"badge text-bg-secondary\">6</span>", first);
        Assert.Contains("Blue book 21<", first);
        Assert.DoesNotContain("Travel book 17<", first);
        var second = await PageAsync(browser, $"{Categories}/{books}?products.sort=Price&products.page=2");
        Assert.Contains("Travel book 17<", second);
        Assert.Contains("Page 2 of 2", second);
        var down = await PageAsync(browser, $"{Categories}/{books}?products.sort=-Price");
        Assert.True(down.IndexOf("Travel book 17<", StringComparison.Ordinal) is > 0 and var top && top < down.IndexOf("Small book 1<", StringComparison.Ordinal));
    }

    [ShopFact]
    public async Task A_resource_without_Show_shows_its_columns_and_inputs()
    {
        var id = await _app.ShopAsync(shop => shop.Campaigns.Where(c => c.Name == "Summer sale").Select(c => c.Id).FirstAsync());
        var html = await PageAsync(await _app.AdminAsync(), $"/admin/campaigns/{id}");
        Assert.Contains("Summer sale", html);
        Assert.Contains("20% off lamps", html);
    }

    [ShopFact]
    public async Task A_missing_row_and_a_missing_permission_have_no_detail_page()
    {
        var browser = await _app.AdminAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await browser.Client.GetAsync("/admin/products/999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.Client.GetAsync("/admin/products/abc")).StatusCode);

        var id = await ProductAsync("Small book 1");
        var reader = await _app.LimitedAsync("GET /admin/products");
        Assert.NotEqual(HttpStatusCode.OK, (await reader.Client.GetAsync($"/admin/products/{id}")).StatusCode);
        Assert.DoesNotContain("title=\"View\"", (await reader.ListAsync("/admin/products")).Html);

        var viewer = await _app.LimitedAsync("GET /admin/products", "GET /admin/products/*");
        var html = await PageAsync(viewer, $"/admin/products/{id}");
        Assert.Contains("Small book 1", html);
        Assert.DoesNotContain("data-sa-delete", html);
    }

    // Trees

    [ShopFact]
    public async Task A_tree_replaces_the_list()
    {
        var html = await PageAsync(await _app.AdminAsync(), Categories);
        Assert.Contains("data-sa-tree ", html);
        var novelsId = await IdAsync("Novels");
        var books = html.IndexOf($"data-sa-tree-item=\"{await IdAsync("Books")}\"", StringComparison.Ordinal);
        var novels = html.IndexOf($"data-sa-tree-item=\"{novelsId}\"", StringComparison.Ordinal);
        var lamps = html.IndexOf($"data-sa-tree-item=\"{await IdAsync("Lamps")}\"", StringComparison.Ordinal);
        Assert.True(books < novels && novels < lamps, "Novels is below Books, before Lamps.");
        Assert.Contains("data-sa-tree-order", html);
        Assert.Contains("href=\"/admin/categories/create\"", html);
        Assert.Contains($"href=\"/admin/categories/{novelsId}/edit\"", html);
        Assert.Contains($"href=\"/admin/categories/{novelsId}\"", html);
        Assert.Contains("Delete &quot;Books&quot; and the rows below it?", html);
    }

    [ShopFact]
    public async Task Saving_the_order_of_a_tree()
    {
        var browser = await _app.AdminAsync();
        var mugs = await IdAsync("Mugs");
        var lamps = await IdAsync("Lamps");
        var (status, location) = await SaveTreeAsync(browser, await OrderAsync((mugs, lamps)));
        Assert.Equal((HttpStatusCode.SeeOther, Categories), (status, location));
        Assert.Contains("The order is saved.", await PageAsync(browser, Categories));
        var saved = await _app.ShopAsync(shop => shop.Categories.AsNoTracking().FirstAsync(c => c.Id == mugs));
        Assert.Equal(lamps, saved.ParentId);
        var below = await _app.ShopAsync(shop => shop.Categories.AsNoTracking().Where(c => c.ParentId == lamps).OrderBy(c => c.Position).Select(c => c.Id).ToListAsync());
        Assert.Equal(mugs, below[^1]);
        Assert.Equal(Enumerable.Range(1, below.Count), await _app.ShopAsync(shop => shop.Categories.Where(c => c.ParentId == lamps).OrderBy(c => c.Position).Select(c => c.Position).ToListAsync()));

        // Back to the top.
        await SaveTreeAsync(browser, await OrderAsync((mugs, null)));
        Assert.Null((await _app.ShopAsync(shop => shop.Categories.AsNoTracking().FirstAsync(c => c.Id == mugs))).ParentId);
    }

    [ShopFact]
    public async Task A_tree_refuses_an_order_of_other_rows_or_too_deep()
    {
        var browser = await _app.AdminAsync();
        var before = await ParentsAsync();

        var all = JsonSerializer.Deserialize<List<JsonElement>>(await OrderAsync())!;
        await SaveTreeAsync(browser, JsonSerializer.Serialize(all.Skip(1)));
        Assert.Contains("Someone added or deleted a row meanwhile", await PageAsync(browser, Categories));

        // Books > Novels > Comics > Desk lamps is four levels, and the tree allows three.
        var (novels, comics, desk) = (await IdAsync("Novels"), await IdAsync("Comics"), await IdAsync("Desk lamps"));
        await SaveTreeAsync(browser, await OrderAsync((comics, novels), (desk, comics)));
        Assert.Contains("3 levels deep at most", await PageAsync(browser, Categories));

        await SaveTreeAsync(browser, "not json");
        Assert.Contains("The order could not be read", await PageAsync(browser, Categories));
        Assert.Equal(before, await ParentsAsync());
    }

    [ShopFact]
    public async Task Deleting_a_row_of_a_tree_deletes_the_rows_below_it()
    {
        var ids = await _app.ShopAsync(async shop =>
        {
            var top = new Category { Name = "Gadgets", Position = 90 };
            shop.Categories.Add(top);
            await shop.SaveChangesAsync();
            var middle = new Category { Name = "Phones", ParentId = top.Id, Position = 1 };
            shop.Categories.Add(middle);
            await shop.SaveChangesAsync();
            var bottom = new Category { Name = "Cases", ParentId = middle.Id, Position = 1 };
            shop.Categories.Add(bottom);
            await shop.SaveChangesAsync();
            return new[] { top.Id, middle.Id, bottom.Id };
        });

        var browser = await _app.AdminAsync();
        var token = Regex.Match(await PageAsync(browser, Categories), "data-token=\"([^\"]+)\"").Groups[1].Value;
        var (status, body) = await browser.PostWithTokenAsync(Categories + "/delete", WebUtility.HtmlDecode(token), ("ids", ids[0].ToString()));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body.GetProperty("done").GetBoolean());
        Assert.False(await _app.ShopAsync(shop => shop.Categories.AnyAsync(c => ids.Contains(c.Id))));
    }

    [ShopFact]
    public async Task The_parent_menu_of_a_tree_leaves_out_the_row_its_rows_and_what_is_too_deep()
    {
        var browser = await _app.AdminAsync();
        var (booksId, novels, comics, desk, lamps) = (await IdAsync("Books"), await IdAsync("Novels"), await IdAsync("Comics"), await IdAsync("Desk lamps"), await IdAsync("Lamps"));
        var create = await browser.FormAsync(Categories + "/create");
        Assert.Contains("None (at the top)", create.Html);
        Assert.Contains($"<option value=\"{novels}\"", create.Html);

        // Books has rows below it, so it can't go below a row of the second level: the tree allows three.
        var books = await browser.FormAsync($"{Categories}/{booksId}/edit");
        Assert.Contains($"<option value=\"{lamps}\"", books.Html);
        Assert.DoesNotContain($"<option value=\"{booksId}\"", books.Html);
        Assert.DoesNotContain($"<option value=\"{novels}\"", books.Html);
        Assert.DoesNotContain($"<option value=\"{comics}\"", books.Html);
        Assert.DoesNotContain($"<option value=\"{desk}\"", books.Html);

        var (status, _, _) = await browser.SendAsync(Categories + "/create", new[] { ("Name", "Lamp shades"), ("ParentId", lamps.ToString()), ("_after", "list") });
        Assert.Equal(HttpStatusCode.SeeOther, status);
        var shades = await _app.ShopAsync(shop => shop.Categories.AsNoTracking().FirstAsync(c => c.Name == "Lamp shades"));
        var siblings = await _app.ShopAsync(shop => shop.Categories.Where(c => c.ParentId == lamps && c.Id != shades.Id).MaxAsync(c => c.Position));
        Assert.Equal((lamps, siblings + 1), (shades.ParentId, shades.Position));

        var (refused, _, page) = await browser.SendAsync(Categories + "/create", new[] { ("Name", "Nowhere"), ("ParentId", "999"), ("_after", "list") });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused);
        Assert.NotEmpty(page.Problems);
    }

    // Pages

    [ShopFact]
    public async Task A_page_of_widgets()
    {
        var html = await PageAsync(await _app.AdminAsync(), "/admin/reports");
        Assert.Contains("Stock by status", html);
        Assert.Contains("class=\"nav nav-tabs", html);
        Assert.Contains("Published", html);
    }

    [ShopFact]
    public async Task A_form_page_checks_the_values_and_hands_them_over()
    {
        var browser = await _app.AdminAsync();
        var page = await browser.FormAsync("/admin/announce");
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("data-sa-confirm=\"Publish this announcement on the website?\"", page.Html);
        Assert.Contains("Shows a message on the website.", page.Html);

        var (refused, _, problems) = await browser.SendAsync("/admin/announce", new[] { ("Subject", ""), ("Text", "") });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused);
        Assert.Equal(2, problems.Problems.Count);

        var (status, location, _) = await browser.SendAsync("/admin/announce", new[] { ("Subject", "Closed on Friday"), ("Text", "All day."), ("Urgent", "true") });
        Assert.Equal((HttpStatusCode.SeeOther, "/admin/announce"), (status, location));
        Assert.Contains("\"Closed on Friday\" is on the website, at the top.", WebUtility.HtmlDecode(await PageAsync(browser, "/admin/announce")));
    }

    [ShopFact]
    public async Task Steps_go_on_back_and_finish()
    {
        var browser = await _app.AdminAsync();
        var first = await browser.FormAsync("/admin/invite");
        Assert.Contains("sa-step-now", first.Html);
        Assert.Contains("Step 1 of 2", first.Html);

        var (refused, _, problems) = await PostStepAsync(browser, first, ("Name", ""), ("Email", "nobody"), ("_goto", "next"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused);
        Assert.Equal(2, problems.Problems.Count);

        var (status, _, second) = await PostStepAsync(browser, problems, ("Name", "Rahim"), ("Email", "rahim@example.com"), ("_goto", "next"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Step 2 of 2", second.Html);

        // Back shows the values of the first step again.
        var (_, _, back) = await PostStepAsync(browser, second, ("Gift", "mug"), ("_goto", "back"));
        Assert.Equal("Rahim", back.Value("Name"));
        var (_, _, again) = await PostStepAsync(browser, back, ("Name", "Rahim"), ("Email", "rahim@example.com"), ("_goto", "next"));
        Assert.Contains("<option value=\"mug\" selected", again.Html);

        var (done, location, _) = await PostStepAsync(browser, again, ("Gift", "mug"), ("_goto", "next"));
        Assert.Equal((HttpStatusCode.SeeOther, "/admin/invite"), (done, location));
        Assert.Contains("Rahim is invited, with a mug.", await PageAsync(browser, "/admin/invite"));
    }

    [ShopFact]
    public async Task Steps_refuse_values_of_another_user_or_tampered()
    {
        var browser = await _app.AdminAsync();
        var first = await browser.FormAsync("/admin/invite");
        var (_, _, second) = await PostStepAsync(browser, first, ("Name", "Rahim"), ("Email", "rahim@example.com"), ("_goto", "next"));

        var other = await _app.LimitedAsync("GET,POST /admin/invite");
        var stolen = await other.FormAsync("/admin/invite");
        var (status, _, page) = await other.SendAsync("/admin/invite", new[] { ("_steps", second.Value("_steps")!), ("_step", "1"), ("Gift", "bag"), ("_goto", "next") });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("start again", page.Html);
        Assert.Contains("Step 1 of 2", page.Html);
        Assert.NotNull(stolen.Token);

        var (_, _, tampered) = await PostStepAsync(browser, second, ("_steps", "x" + second.Value("_steps")), ("Gift", "bag"), ("_goto", "next"));
        Assert.Contains("start again", tampered.Html);
    }

    [ShopFact]
    public async Task The_home_page_and_the_top_bar()
    {
        var browser = await _app.AdminAsync();
        var home = await PageAsync(browser, "/admin");
        Assert.Contains("Latest products", home);
        Assert.Contains("data-manual=\"dashboard\"", home);
        Assert.Contains("_content/SuperAdmin.Panel/panel.css", home);
        Assert.Contains("Demo shop", home);
        Assert.Contains("Demo shop", await PageAsync(browser, "/admin/products"));
    }

    [ShopFact]
    public async Task Pages_need_their_permission()
    {
        var reader = await _app.LimitedAsync("GET /admin/announce");
        Assert.Equal(HttpStatusCode.OK, (await reader.FormAsync("/admin/announce")).Status);
        var (status, _, _) = await reader.SendAsync("/admin/announce", new[] { ("Subject", "x"), ("Text", "y") });
        Assert.NotEqual(HttpStatusCode.SeeOther, status);
        Assert.NotEqual(HttpStatusCode.OK, (await reader.Client.GetAsync("/admin/reports")).StatusCode);
    }

    private static async Task<string> PageAsync(Browser browser, string url)
    {
        var response = await browser.Client.GetAsync(url);
        var html = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url} answered {(int)response.StatusCode}: {html[..Math.Min(html.Length, 600)]}");
        return html;
    }

    private static Task<(HttpStatusCode, string?, FormView)> PostStepAsync(Browser browser, FormView page, params (string Key, string Value)[] values)
    {
        var sent = values.ToList();
        if (sent.All(v => v.Key != "_steps"))
        {
            sent.Add(("_steps", page.Value("_steps")!));
        }

        sent.Add(("_step", page.Value("_step")!));
        return browser.SendAsync("/admin/invite", sent);
    }

    private static async Task<(HttpStatusCode Status, string? Location)> SaveTreeAsync(Browser browser, string order)
    {
        var page = await PageAsync(browser, Categories);
        var token = WebUtility.HtmlDecode(Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value);
        var response = await browser.Client.PostAsync(Categories + "/tree", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["order"] = order,
        }));
        return (response.StatusCode, response.Headers.Location?.OriginalString);
    }

    private Task<int> ProductAsync(string name) => _app.ShopAsync(shop => shop.Products.Where(p => p.Name == name).Select(p => p.Id).FirstAsync());

    private Task<int> IdAsync(string name) => _app.ShopAsync(shop => shop.Categories.Where(c => c.Name == name).Select(c => c.Id).FirstAsync());

    private Task<List<(int, int?, int)>> ParentsAsync() =>
        _app.ShopAsync(async shop => (await shop.Categories.AsNoTracking().OrderBy(c => c.Id).ToListAsync()).Select(c => (c.Id, c.ParentId, c.Position)).ToList());

    /// <summary>The order of the tree as the page sends it, with some rows moved to the end of a new parent.</summary>
    private async Task<string> OrderAsync(params (int Row, int? Parent)[] moves)
    {
        var rows = await _app.ShopAsync(shop => shop.Categories.AsNoTracking().OrderBy(c => c.Position).ThenBy(c => c.Id).ToListAsync());
        var parents = rows.ToDictionary(c => c.Id, c => c.ParentId);
        var order = rows.Select(c => c.Id).ToList();
        foreach (var (row, parent) in moves)
        {
            parents[row] = parent;
            order.Remove(row);
            order.Add(row);
        }

        object Level(int? parent) => order.Where(id => parents[id] == parent).Select(id => new { id, children = Level(id) }).ToList();
        return JsonSerializer.Serialize(Level(null));
    }
}

public sealed class PageTests(ShopFactory app) : PageTestsOn<ShopFactory>(app);

[NeedsServer("SA_TEST_POSTGRES")]
public sealed class PostgresPageTests(PostgresShopFactory app) : PageTestsOn<PostgresShopFactory>(app);

#if !NO_MYSQL_ORACLE
[NeedsServer("SA_TEST_MYSQL")]
public sealed class MySqlPageTests(MySqlShopFactory app) : PageTestsOn<MySqlShopFactory>(app);
#endif

/// <summary>Mistakes in the description of a detail page, a tree or a page, which stop the application when it starts.</summary>
public sealed class PageSetupTests
{
    private static readonly Microsoft.EntityFrameworkCore.Metadata.IModel Model =
        new LabDbContext(new DbContextOptionsBuilder<LabDbContext>().UseSqlite("Data Source=:memory:").Options).Model;

    private static Microsoft.EntityFrameworkCore.Metadata.IEntityType Items => Model.FindEntityType(typeof(Item))!;

    [Theory]
    [InlineData("Sortable")]
    [InlineData("Searchable")]
    [InlineData("Hide")]
    public void A_detail_page_refuses_options_of_the_list(string option)
    {
        var show = new Show<Item>(Items);
        var field = show.Field(i => i.Code);
        _ = option switch
        {
            "Sortable" => field.Sortable(),
            "Searchable" => field.Searchable(),
            _ => field.Hide(),
        };
        Assert.Contains(option, Assert.Throws<InvalidOperationException>(show.Check).Message);
    }

    [Fact]
    public void A_tree_needs_its_order_and_a_parent_of_the_type_of_the_key()
    {
        Assert.Contains("order", Assert.Throws<InvalidOperationException>(new Tree<Item>(Items).Complete).Message);
        Assert.Contains("title", Assert.Throws<InvalidOperationException>(new Tree<Item>(Items).Order(i => i.Rank).Complete).Message);

        var ranked = new Tree<Item>(Items).Title(i => i.Code).Order(i => i.Rank);
        ranked.Complete();
        Assert.Equal(("ParentId", "Rank"), (ranked.ParentProperty.Name, ranked.OrderProperty.Name));

        Assert.ThrowsAny<Exception>(() => new Tree<Item>(Items).Title(i => i.Code).Order(i => i.Weight).Complete());
        Assert.ThrowsAny<Exception>(() => new Tree<Item>(Items).MaxDepth(0));
    }

    [Fact]
    public void TreeParent_needs_a_tree()
    {
        var form = new Form<Item>(Items);
        form.TreeParent(i => i.ParentId);
        Assert.Contains("override Tree", Assert.Throws<InvalidOperationException>(() => form.BindTree(null)).Message);
    }

    [Fact]
    public void A_form_page_refuses_what_needs_a_row()
    {
        Assert.Contains("needs a row", Assert.Throws<InvalidOperationException>(() => PageForms.Build<Announcement>(f => f.Image(a => a.Subject), "The page")).Message);
        Assert.Contains("no column", Assert.Throws<InvalidOperationException>(() => PageForms.Build<Announcement>(f => f.Text(a => a.Subject).Unique(), "The page")).Message);
        Assert.Contains("no inputs", Assert.Throws<InvalidOperationException>(() => PageForms.Build<Announcement>(_ => { }, "The page")).Message);
    }

    [Fact]
    public void Slugs_are_unique_across_resources_and_pages()
    {
        var options = new SuperAdminPanelOptions().Resource<CategoryResource>("shop");
        Assert.Throws<ArgumentException>(() => options.Page("shop", null, _ => Task.FromResult<PanelWidget?>(null)));
        Assert.Throws<ArgumentException>(() => options.Steps("auth/x", null, _ => { }));
        Assert.Throws<ArgumentException>(() => new PanelSteps().Step<Invitee>("a b", "A", _ => { }));
    }

    [Fact]
    public async Task Widgets_escape_text_and_keep_html()
    {
        var context = new PanelContext(new DefaultHttpContext { RequestServices = new ServiceCollection().BuildServiceProvider() }, AccessSnapshot.System);
        var html = await PanelWidget.HtmlAsync(new Row
        {
            new InfoBox { Title = "<b>Orders</b>", Value = 1234.5m, Url = "/admin/orders" },
            new Span { Width = 4, Content = new Table { Headers = new[] { "A" }, Rows = new[] { new object?[] { "<i>x</i>" } } } },
            new Html("<em>kept</em>"),
            "line one\nline two",
        }, context);
        Assert.Contains("&lt;b&gt;Orders&lt;/b&gt;", html);
        Assert.Contains("&lt;i&gt;x&lt;/i&gt;", html);
        Assert.Contains("<em>kept</em>", html);
        Assert.Contains("col-lg-4", html);
        Assert.Contains("class=\"sa-text\"", html);
        Assert.Contains("1,234.5", html);
    }
}
