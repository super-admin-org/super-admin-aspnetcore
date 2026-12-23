using System.IO.Compression;
using System.Net;
using System.Xml.Linq;

namespace SuperAdmin.Panel.Tests;

/// <summary>Lists that only show rows, on the sample shop. Nothing here changes a row.</summary>
public abstract class ListTestsOn<TFactory> : IClassFixture<TFactory>
    where TFactory : ShopFactory
{
    private const string Products = "/admin/products";

    private readonly ShopFactory _app;

    protected ListTestsOn(TFactory app) => _app = app;

    [ShopFact]
    public async Task Shows_the_first_page_in_the_saved_order()
    {
        var page = await (await _app.AdminAsync()).ListAsync(Products);
        Assert.Equal(new[] { "SA-1001", "SA-1002", "SA-1003" }, page.Column("Sku").Take(3));
        Assert.Equal(10, page.Keys.Count);
        Assert.Contains("1–10 of 24 rows", WebUtility.HtmlDecode(page.Html));
        Assert.Contains("data-sa-drag", page.Html);
        Assert.Equal("$5.50", page.Column("Price")[0]);
        Assert.Contains("$352.50", page.Html); // the total of all pages
        Assert.Contains("Sold out: 4.", page.Html);
        Assert.Contains("In review", page.Column("Status")[0]);
        Assert.Contains("text-bg-warning", page.Cells("Status")[0]);
        Assert.Contains("src=\"/uploads/book.svg\"", page.Cells("Photo")[0]);
        Assert.Equal("Handmade", page.Column("Tags")[0]);
        Assert.DoesNotContain("Stock", page.Headings);
    }

    [ShopTheory]
    [InlineData("?sort=Name", "Blue book 21")]
    [InlineData("?sort=-Name", "Travel mug 23")]
    [InlineData("?sort=-Price&size=50", "Quiet bag 24")]
    [InlineData("?sort=nothing", "Small book 1")]
    [InlineData("?page=3", "Blue book 21")]
    [InlineData("?page=99", "Blue book 21")]
    [InlineData("?page=-1", "Small book 1")]
    [InlineData("?size=7", "Small book 1")]
    [InlineData("?q=LAMP+14", "Large lamp 14")]
    [InlineData("?q=sa-1005", "Travel book 5")]
    [InlineData("?f.CategoryId=2", "Large lamp 2")]
    [InlineData("?f.Status=Published&f.Status=Draft", "Large lamp 2")]
    [InlineData("?f.Price.from=20&f.Price.to=20.5", "Classic bag 16")]
    [InlineData("?f.CreatedAt.from=2026-01-10&f.CreatedAt.to=2026-01-10", "Blue book 9")]
    [InlineData("?f.Stock=20&f.Stock.how=above", "Blue book 21")]
    [InlineData("?f.tag=Sale", "Large lamp 2")]
    [InlineData("?tab=featured", "Quiet lamp 6")]
    [InlineData("?f.Name=quiet&tab=featured&sort=-Name", "Quiet lamp 6")]
    public async Task First_row_of(string query, string name)
    {
        var page = await (await _app.AdminAsync()).ListAsync(Products + query);
        Assert.Equal(name, page.Column("Name")[0]);
    }

    [ShopFact]
    public async Task A_value_that_cannot_be_read_shows_a_problem_and_no_rows()
    {
        var page = await (await _app.AdminAsync()).ListAsync(Products + "?f.Price.from=abc");
        Assert.Empty(page.Keys);
        Assert.Contains("Enter a number.", page.Html);
        Assert.Contains("No rows match.", page.Html);
    }

    [ShopFact]
    public async Task Links_keep_what_the_admin_chose()
    {
        var page = await (await _app.AdminAsync()).ListAsync(Products + "?q=a&sort=Name&size=10&cols=Name&cols=Price&page=2&utm=x");
        Assert.Equal(new[] { "Name", "Price" }, page.Headings.Where(h => h is "Name" or "Price" or "SKU"));
        Assert.Contains("href=\"/admin/products?q=a&amp;size=10&amp;cols=Name&amp;cols=Price&amp;sort=-Name\"", page.Html);
        Assert.Contains("/admin/products/export?q=a&amp;sort=Name&amp;size=10&amp;cols=Name&amp;cols=Price&amp;format=csv", page.Html);
        Assert.DoesNotContain("utm", page.Html);
        Assert.DoesNotContain("data-sa-drag", page.Html); // sorted by a column
        Assert.Contains("Reorder", page.Html);
    }

    [ShopFact]
    public async Task Text_of_the_url_and_the_database_is_escaped()
    {
        var page = await (await _app.AdminAsync()).ListAsync(Products + "?q=" + Uri.EscapeDataString("\"><script>alert(1)</script>"));
        Assert.DoesNotContain("<script>alert", page.Html);
    }

    [ShopFact]
    public async Task Relationships_and_two_part_keys()
    {
        var browser = await _app.AdminAsync();
        var page = await browser.ListAsync("/admin/prices");
        Assert.Equal(6, page.Keys.Count);
        Assert.Equal("Product", page.Headings[1]);
        Assert.Contains(page.Keys, k => k.EndsWith(",EUR", StringComparison.Ordinal));
        Assert.Equal(page.Column("Product.Name").Order(StringComparer.Ordinal), page.Column("Product.Name"));
        var down = await browser.ListAsync("/admin/prices?sort=-Product.Category.Name");
        var categories = down.Column("Product.Category.Name");
        var named = categories.Where(c => c != "").ToList();
        Assert.Equal("Lamps", named[0]);
        Assert.Equal(named.Order(StringComparer.Ordinal).Reverse(), named);
        Assert.True(categories[0] == "" || categories[^1] == ""); // the product without a category: the database decides the end
        Assert.Equal(2, (await browser.ListAsync("/admin/prices?q=lamp")).Keys.Count);
    }

    [ShopFact]
    public async Task Csv_follows_the_filters_the_columns_and_the_checked_rows()
    {
        var browser = await _app.AdminAsync();
        var response = await browser.Client.GetAsync(Products + "/export?format=csv&q=lamp&sort=-Name&cols=Name&cols=Price&cols=Status&cols=Flags&cols=Words");
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("products.csv", response.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var lines = System.Text.Encoding.UTF8.GetString(bytes[3..]).TrimEnd().Split("\r\n");
        Assert.Equal("Name,Price,Status,Flags,Words", lines[0]);
        Assert.Equal(7, lines.Length);
        Assert.Matches("^Quiet lamp 6,10\\.50?,Draft,Featured,7", lines[1]); // PostgreSQL keeps the scale of the column

        var ids = (await browser.ListAsync(Products + "?q=lamp")).Keys;
        var picked = await browser.Client.GetStringAsync($"{Products}/export?format=csv&ids={ids[1]}&ids={ids[0]}");
        Assert.Equal(3, picked.TrimEnd().Split("\r\n").Length);
        Assert.Single((await browser.Client.GetStringAsync(Products + "/export?format=csv&ids=x")).TrimEnd().Split("\r\n"));
        Assert.Equal(5, (await browser.Client.GetStringAsync(Products + "/export?format=csv&page=3&size=10")).TrimEnd().Split("\r\n").Length);
        Assert.Single((await browser.Client.GetStringAsync(Products + "/export?format=csv&page=2147483647&size=100")).TrimEnd().Split("\r\n"));
    }

    [ShopFact]
    public async Task Excel_file_holds_numbers_as_numbers()
    {
        var browser = await _app.AdminAsync();
        using var archive = new ZipArchive(new MemoryStream(await browser.Client.GetByteArrayAsync(Products + "/export?format=xlsx&cols=Name&cols=Price")));
        foreach (var part in archive.Entries)
        {
            using var stream = part.Open();
            XDocument.Load(stream); // every part is well formed
        }

        using var sheet = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var rows = XDocument.Load(sheet).Descendants(ns + "row").ToList();
        Assert.Equal(25, rows.Count);
        Assert.Equal(5.5m, decimal.Parse(rows[1].Elements(ns + "c").Last().Element(ns + "v")!.Value, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("Small book 1", rows[1].Elements(ns + "c").First().Value);
    }

    [ShopFact]
    public async Task Buttons_and_urls_follow_the_permissions()
    {
        var reader = await _app.LimitedAsync("GET /admin/products");
        var page = await reader.ListAsync(Products);
        foreach (var part in new[] { "data-sa-delete", "data-sa-drag", "data-sa-edit=\"", "data-sa-switch=\"", "data-sa-select=\"", "data-sa-action=", "/export", "/edit\"", "data-sa-pick", "data-sa-save-order" })
        {
            Assert.DoesNotContain(part, page.Html);
        }

        Assert.Equal("Books", page.Column("CategoryId")[0]);
        Assert.Equal("Published", page.Column("Flags")[1]);
        foreach (var path in new[] { "/delete", "/inline", "/order", "/actions/publish", "/actions/change-price", "/actions/count" })
        {
            var (status, _) = await reader.PostWithTokenAsync(Products + path, page.Token, ("ids", page.Keys[0]));
            Assert.True(status == HttpStatusCode.Forbidden, $"{path} answered {status}");
        }

        Assert.NotEqual(HttpStatusCode.OK, (await reader.Client.GetAsync(Products + "/export?format=csv")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await reader.Client.GetAsync("/admin/categories")).StatusCode);
    }

    [ShopFact]
    public async Task One_permission_opens_one_button()
    {
        var clerk = await _app.LimitedAsync("GET /admin/products", "POST /admin/products/actions/count", "GET /admin/products/*/edit");
        var page = await clerk.ListAsync(Products);
        Assert.Contains("data-sa-action=\"count\"", page.Html);
        Assert.DoesNotContain("data-sa-action=\"publish\"", page.Html);
        Assert.Contains($"/admin/products/{page.Keys[0]}/edit", page.Html);
        var (status, body) = await clerk.PostWithTokenAsync(Products + "/actions/count", page.Token);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("items in stock", body.GetProperty("dialog").GetString());
    }

    [ShopFact]
    public async Task Needs_a_sign_in_and_a_token()
    {
        var browser = await _app.AdminAsync();
        foreach (var path in new[] { "/delete", "/inline", "/order", "/actions/publish" })
        {
            var (status, body) = await browser.PostWithTokenAsync(Products + path, "wrong", ("ids", "1"));
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Contains("out of date", body.GetProperty("message").GetString());
        }

        var stranger = _app.CreateClient(new() { AllowAutoRedirect = false });
        Assert.StartsWith("/admin/auth/login", (await stranger.GetAsync(Products)).Headers.Location!.PathAndQuery);
    }

    [ShopFact]
    public async Task The_manual_names_the_list()
    {
        var page = await (await _app.AdminAsync()).ListAsync(Products);
        Assert.Contains("How to use this page", page.Html);
        Assert.Contains("The list of Products.", page.Html);
    }

    [ShopFact]
    public async Task The_routes_page_knows_every_url_of_a_list()
    {
        var html = await (await _app.AdminAsync()).Client.GetStringAsync("/admin/auth/routes");
        foreach (var url in new[] { "/admin/products", "/admin/products/export", "/admin/products/delete", "/admin/products/inline", "/admin/products/order", "/admin/products/actions/publish" })
        {
            Assert.Contains(url, html);
        }
    }

    [ShopFact]
    public async Task Works_below_a_base_path()
    {
        var browser = await _app.AdminAsync();
        var page = await browser.ListAsync("/shop" + Products + "?q=lamp");
        Assert.Contains("data-url=\"/shop/admin/products\"", page.Html);
        Assert.Contains("/shop/admin/products/export?q=lamp&amp;format=csv", page.Html);
        Assert.Contains($"href=\"/shop/admin/products/{page.Keys[0]}/edit\"", page.Html);
        Assert.Contains("src=\"/shop/uploads/lamp.svg\"", page.Html);
        Assert.Contains("href=\"/shop/admin/products?q=lamp&amp;sort=Name\"", page.Html);
    }
}

public sealed class ListTests(ShopFactory app) : ListTestsOn<ShopFactory>(app);

[NeedsServer("SA_TEST_POSTGRES")]
public sealed class PostgresListTests(PostgresShopFactory app) : ListTestsOn<PostgresShopFactory>(app);

#if !NO_MYSQL_ORACLE
[NeedsServer("SA_TEST_MYSQL")]
public sealed class MySqlListTests(MySqlShopFactory app) : ListTestsOn<MySqlShopFactory>(app);
#endif
