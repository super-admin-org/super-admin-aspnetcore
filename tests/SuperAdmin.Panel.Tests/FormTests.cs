using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace SuperAdmin.Panel.Tests;

/// <summary>The create and edit pages. Each test has rows of its own, and the tests of one class run one after another.</summary>
public abstract class FormTestsOn<TFactory> : IClassFixture<TFactory>
    where TFactory : ShopFactory
{
    private const string Cards = "/admin/lab/cards";
    private const HttpStatusCode Problem = HttpStatusCode.UnprocessableEntity;

    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 };

    private readonly ShopFactory _app;

    protected FormTestsOn(TFactory app) => _app = app;

    /// <summary>An empty lab with the items a, b and c, and these cards.</summary>
    private async Task<List<Card>> CardsAsync(params Card[] cards)
    {
        await _app.LabAsync(new Item { Code = "a" }, new Item { Code = "b" }, new Item { Code = "c" });
        return await _app.InLabAsync(async lab =>
        {
            lab.Cards.AddRange(cards);
            await lab.SaveChangesAsync();
            return cards.ToList();
        });
    }

    private Task<Card?> CardAsync(string title) => _app.InLabAsync(lab => lab.Cards.AsNoTracking()
        .Include(c => c.Lines).Include(c => c.Related).FirstOrDefaultAsync(c => c.Title == title));

    /// <summary>What every card needs: its title, its kind, its year and its amount.</summary>
    private static List<(string, string)> Least(string title, params (string Key, string Value)[] more) =>
        new[] { ("Title", title), ("Kind", "Text"), ("Year", "2030"), ("Amount", "1") }.Where(v => more.All(m => m.Key != v.Item1)).Concat(more).ToList();

    [ShopFact]
    public async Task The_list_links_to_the_pages()
    {
        var cards = await CardsAsync(new Card { Title = "one" });
        var page = await (await _app.AdminAsync()).ListAsync(Cards);
        Assert.Contains($"href=\"{Cards}/create\"", page.Html);
        Assert.Contains($"href=\"{Cards}/{cards[0].Id}/edit\"", page.Html);
    }

    [ShopFact]
    public async Task The_create_page_shows_every_input()
    {
        await CardsAsync();
        var page = await (await _app.AdminAsync()).FormAsync(Cards + "/create");
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("enctype=\"multipart/form-data\"", page.Html);
        Assert.Equal("2030", page.Value("Year"));
        Assert.Contains("name=\"Active\" checked", page.Html);
        Assert.Contains("data-sa-when=\"Kind\" data-sa-value=\"Video\" hidden disabled", page.Html);
        Assert.Contains("name=\"Lines[__row__].Text\"", page.Html);
        Assert.Contains("name=\"Steps[__row__].Name\"", page.Html);
        Assert.Contains("name=\"Address.City\"", page.Html);
        Assert.Contains("<option value=\"1\">a</option>", page.Html);
        Assert.Contains("accept=\".pdf,.txt\"", page.Html);
        Assert.Contains("name=\"Secret_confirmation\"", page.Html);
        Assert.Contains("readonly", Regex(page.Html, "<input [^>]*name=\"Origin\"[^>]*>"));
        Assert.DoesNotContain("_concurrency", page.Html);
    }

    [ShopFact]
    public async Task A_new_card_with_every_input()
    {
        await CardsAsync();
        var (status, location, page) = await (await _app.AdminAsync()).SendAsync(Cards + "/create", new[]
        {
            ("Title", "First card"), ("Email", "a@example.com"), ("Email_confirmation", "a@example.com"), ("Website", "https://example.com"),
            ("Color", "#112233"), ("Secret", "Pass#1234"), ("Secret_confirmation", "Pass#1234"), ("Kind", "Video"),
            ("VideoUrl", "https://video.example.com/1"), ("Amount", "12.5"), ("Stars", "4"), ("Year", "2031"), ("Month", "2026-05"),
            ("StartsOn", "2026-05-01"), ("EndsOn", "2026-05-03"), ("MeetsAt", "2026-05-02T10:30"), ("Opens", "08:15"), ("Active", "true"),
            ("Labels", "red"), ("Labels", "blue"), ("Labels", "red"), ("Links", "https://a.example"), ("Links", " "), ("Days", "1"), ("Days", "3"),
            ("Extras.key", "size"), ("Extras.value", "XL"), ("Extras.key", ""), ("Extras.value", "dropped"), ("ItemId", "2"), ("Related", "1"),
            ("Related", "3"), ("Lines.index", "n1"), ("Lines[n1].Text", "Pen"), ("Lines[n1].Quantity", "2"), ("Lines.index", "n2"),
            ("Lines[n2].Text", "Ink"), ("Lines[n2].Quantity", "5"), ("Address.City", "Dhaka"), ("Address.Zip", "1207"), ("Steps.index", "s1"),
            ("Steps[s1].Name", "Mix"), ("Steps[s1].Minutes", "5"), ("Origin", "hacked"), ("_after", "list"),
        }, ("Picture", "a.png", Png), ("Files", "doc.pdf", "%PDF-1.4"u8.ToArray()), ("Files", "notes.txt", "hello"u8.ToArray()));

        Assert.True(status == HttpStatusCode.SeeOther, string.Join(" | ", page.Problems) + page.Html[..Math.Min(page.Html.Length, 300)]);
        Assert.Equal(Cards, location);
        var card = (await CardAsync("First card"))!;
        Assert.Equal("a@example.com", card.Email);
        Assert.Equal("#112233", card.Color);
        Assert.Equal(PasswordVerificationResult.Success, new PasswordHasher<Card>().VerifyHashedPassword(card, card.Secret!, "Pass#1234"));
        Assert.Equal(CardKind.Video, card.Kind);
        Assert.Equal("https://video.example.com/1", card.VideoUrl);
        Assert.Equal(12.5m, card.Amount);
        Assert.Equal((4, 2031, "2026-05"), (card.Stars, card.Year, card.Month));
        Assert.Equal((new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 3)), (card.StartsOn, card.EndsOn));
        Assert.Equal(new DateTime(2026, 5, 2, 10, 30, 0), card.MeetsAt!.Value, TimeSpan.Zero);
        Assert.Equal(new TimeOnly(8, 15), card.Opens);
        Assert.True(card.Active);
        Assert.Equal(new[] { "red", "blue" }, card.Labels);
        Assert.Equal(new[] { "https://a.example" }, card.Links);
        Assert.Equal(new[] { 1, 3 }, card.Days);
        Assert.Equal(new Dictionary<string, string> { ["size"] = "XL" }, card.Extras);
        Assert.Equal(2, card.ItemId);
        Assert.Equal(new[] { 1, 3 }, card.Related.Select(i => i.Id).Order());
        Assert.Equal(new[] { ("Ink", 5), ("Pen", 2) }, card.Lines.Select(l => (l.Text, l.Quantity)).Order());
        Assert.Equal(("Dhaka", "1207"), (card.Address!.City, card.Address.Zip));
        Assert.Equal("Mix", Assert.Single(card.Steps).Name);
        Assert.Equal("lab", card.Origin);
        Assert.Equal(1, card.Version);
        Assert.Matches("^cards/[0-9a-f]{32}\\.png$", card.Picture);
        Assert.True(File.Exists(Path.Combine(_app.Uploads, card.Picture!)));
        Assert.Equal(new[] { ".pdf", ".txt" }, card.Files.Select(Path.GetExtension));
        Assert.All(card.Files, f => Assert.True(File.Exists(Path.Combine(_app.Uploads, f))));
    }

    [ShopFact]
    public async Task Problems_come_back_with_the_values_and_nothing_is_saved()
    {
        await CardsAsync();
        var before = Directory.Exists(_app.Uploads) ? Directory.GetFiles(_app.Uploads, "*", SearchOption.AllDirectories).Length : 0;
        var (status, _, page) = await (await _app.AdminAsync()).SendAsync(Cards + "/create", new[]
        {
            ("Title", ""), ("Email", "bad"), ("Email_confirmation", "bad"), ("Secret", "abc"), ("Secret_confirmation", "abd"), ("Kind", "Video"),
            ("Amount", "5000"), ("Year", "2030"), ("Month", "2026-13"), ("StartsOn", "2026-05-03"), ("EndsOn", "2026-05-01"), ("Days", "9"),
            ("ItemId", "999"), ("Color", "red"), ("Lines.index", "n1"), ("Lines[n1].Text", ""), ("Lines[n1].Quantity", "0"),
            ("Steps.index", "s1"), ("Steps[s1].Name", ""), ("Steps[s1].Minutes", "5"),
        }, ("Picture", "fake.png", "not a picture"u8.ToArray()), ("Files", "evil.html", "<script>"u8.ToArray()));

        Assert.Equal(Problem, status);
        foreach (var expected in new[]
        {
            "Enter a value.", "Enter an email address, such as name@example.com.", "The two passwords are not the same.", "Enter at most 1000.",
            "Enter a month, such as 2026-05.", "The end can't be before the start.", "Choose one of the options.", "Enter a colour, such as #1e90ff.",
            "Enter at least 1.", "\"fake.png\" is not a picture of the type .png.", "Choose a file of the type .pdf, .txt.",
        })
        {
            Assert.Contains(expected, page.Problems);
        }

        // The required URL of a video, the title, the text of the line and the name of the step.
        Assert.Equal(4, page.Problems.Count(p => p == "Enter a value."));
        Assert.Equal("bad", page.Value("Email"));
        Assert.Equal("", page.Value("Secret"));
        Assert.Contains("name=\"Lines[n1].Text\"", page.Html);
        Assert.Contains("data-sa-when=\"Kind\" data-sa-value=\"Video\">", page.Html);
        Assert.Equal(0, await _app.InLabAsync(lab => lab.Cards.CountAsync()));
        Assert.Equal(before, Directory.Exists(_app.Uploads) ? Directory.GetFiles(_app.Uploads, "*", SearchOption.AllDirectories).Length : 0);
    }

    [ShopFact]
    public async Task A_check_of_the_application_sees_the_other_values()
    {
        await CardsAsync();
        var (status, _, page) = await (await _app.AdminAsync()).SendAsync(Cards + "/create", Least("x", ("Active", "true"), ("Amount", "0")));
        Assert.Equal(Problem, status);
        Assert.Contains("An active card needs an amount.", page.Problems);
    }

    [ShopFact]
    public async Task Inputs_that_do_not_show_are_not_saved()
    {
        await CardsAsync();
        var (status, _, _) = await (await _app.AdminAsync()).SendAsync(Cards + "/create", Least("text card", ("VideoUrl", "https://video.example.com")));
        Assert.Equal(HttpStatusCode.SeeOther, status);
        Assert.Null((await CardAsync("text card"))!.VideoUrl);
    }

    [ShopFact]
    public async Task Edit_keeps_the_password_and_the_files_until_they_change()
    {
        var picture = "cards/" + Guid.NewGuid().ToString("N") + ".png";
        var file = "files/" + Guid.NewGuid().ToString("N") + ".pdf";
        foreach (var path in new[] { picture, file })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_app.Uploads, path))!);
            await File.WriteAllBytesAsync(Path.Combine(_app.Uploads, path), Png);
        }

        var hash = new PasswordHasher<Card>().HashPassword(new Card(), "Old#1234");
        var cards = await CardsAsync(new Card
        {
            Title = "kept", Year = 2030, Amount = 1, Secret = hash, Picture = picture, Files = { file }, Extras = { ["size"] = "XL" },
            Labels = { "red" }, Address = new Address { City = "Dhaka" }, Steps = { new Step { Name = "Mix", Minutes = 5 } },
        });
        var url = $"{Cards}/{cards[0].Id}/edit";
        var browser = await _app.AdminAsync();
        var edit = await browser.FormAsync(url);
        Assert.Equal(HttpStatusCode.OK, edit.Status);
        Assert.Equal("", edit.Value("Secret"));
        Assert.Equal("0", edit.Value("_concurrency.Version"));
        Assert.Contains("/uploads/" + picture, edit.Html);
        Assert.Equal(("size", "XL"), (edit.Value("Extras.key"), edit.Value("Extras.value")));
        Assert.Equal(("red", "Dhaka", "Mix"), (edit.Value("Labels"), edit.Value("Address.City"), edit.Value("Steps[r0].Name")));

        var (status, location, _) = await browser.SendAsync(url, Least("kept", ("Files.keep", file), ("Files.keep", "../../secret.txt"), ("_after", "edit")));
        Assert.Equal(HttpStatusCode.SeeOther, status);
        Assert.Equal(url, location);
        var card = (await CardAsync("kept"))!;
        Assert.Equal((hash, picture), (card.Secret, card.Picture));
        Assert.Equal(new[] { file }, card.Files);

        (status, _, _) = await browser.SendAsync(url, Least("kept", ("Picture.remove", "1")));
        Assert.Equal(HttpStatusCode.SeeOther, status);
        card = (await CardAsync("kept"))!;
        Assert.Null(card.Picture);
        Assert.Empty(card.Files);
        Assert.False(File.Exists(Path.Combine(_app.Uploads, picture)));
        Assert.False(File.Exists(Path.Combine(_app.Uploads, file)));
    }

    [ShopFact]
    public async Task A_new_file_replaces_the_old_one_and_a_file_of_the_application_stays()
    {
        var cards = await CardsAsync(new Card { Title = "photo", Year = 2030, Amount = 1, Picture = "shared/logo.png" });
        var (status, _, _) = await (await _app.AdminAsync()).SendAsync($"{Cards}/{cards[0].Id}/edit", Least("photo"), ("Picture", "b.png", Png));
        Assert.Equal(HttpStatusCode.SeeOther, status);
        Assert.Matches("^cards/[0-9a-f]{32}\\.png$", (await CardAsync("photo"))!.Picture);
    }

    [ShopFact]
    public async Task A_unique_value_may_stay_but_not_be_taken()
    {
        var cards = await CardsAsync(new Card { Title = "one", Year = 2030, Amount = 1 }, new Card { Title = "two", Year = 2030, Amount = 1 });
        var browser = await _app.AdminAsync();
        var (status, _, page) = await browser.SendAsync($"{Cards}/{cards[1].Id}/edit", Least("one"));
        Assert.Equal(Problem, status);
        Assert.Contains("This value is taken already.", page.Problems);
        (status, _, _) = await browser.SendAsync($"{Cards}/{cards[1].Id}/edit", Least("two"));
        Assert.Equal(HttpStatusCode.SeeOther, status);
    }

    [ShopFact]
    public async Task A_change_of_someone_else_is_not_overwritten()
    {
        var cards = await CardsAsync(new Card { Title = "shared", Year = 2030, Amount = 1 });
        await _app.InLabAsync(lab => lab.Cards.Where(c => c.Id == cards[0].Id).ExecuteUpdateAsync(c => c.SetProperty(x => x.Version, 5)));
        var (status, _, page) = await (await _app.AdminAsync()).SendAsync($"{Cards}/{cards[0].Id}/edit", Least("mine", ("_concurrency.Version", "0")));
        Assert.Equal(Problem, status);
        Assert.Contains("Someone else changed this row meanwhile.", page.Html);
        Assert.Equal("shared", (await _app.InLabAsync(lab => lab.Cards.SingleAsync())).Title);
    }

    [ShopFact]
    public async Task The_rows_of_a_HasMany_change_come_and_go()
    {
        var cards = await CardsAsync(new Card
        {
            Title = "lines", Year = 2030, Amount = 1, Lines = { new CardLine { Text = "Pen", Quantity = 1 }, new CardLine { Text = "Ink", Quantity = 2 } },
        });
        var pen = cards[0].Lines.Single(l => l.Text == "Pen");
        var browser = await _app.AdminAsync();
        var edit = await browser.FormAsync($"{Cards}/{cards[0].Id}/edit");
        Assert.Equal(pen.Id.ToString(), edit.Value("Lines[r0]._key"));

        var (status, _, page) = await browser.SendAsync($"{Cards}/{cards[0].Id}/edit", Least("lines",
            ("Lines.index", "a"), ("Lines[a]._key", pen.Id.ToString()), ("Lines[a].Text", "Pencil"), ("Lines[a].Quantity", "3"),
            ("Lines.index", "b"), ("Lines[b].Text", "Paper"), ("Lines[b].Quantity", "1")));
        Assert.True(status == HttpStatusCode.SeeOther, string.Join(" | ", page.Problems));
        var lines = (await CardAsync("lines"))!.Lines.OrderBy(l => l.Text).ToList();
        Assert.Equal(new[] { ("Paper", 1), ("Pencil", 3) }, lines.Select(l => (l.Text, l.Quantity)));
        Assert.Equal(pen.Id, lines[1].Id);
        Assert.Equal(2, await _app.InLabAsync(lab => lab.Set<CardLine>().CountAsync()));
    }

    [ShopFact]
    public async Task A_hook_can_refuse()
    {
        await CardsAsync();
        var (status, _, page) = await (await _app.AdminAsync()).SendAsync(Cards + "/create", Least("refuse"));
        Assert.Equal(Problem, status);
        Assert.Contains("Not this title.", page.Html);
        Assert.Equal(0, await _app.InLabAsync(lab => lab.Cards.CountAsync()));
    }

    [ShopFact]
    public async Task The_pages_follow_the_permissions()
    {
        var cards = await CardsAsync(new Card { Title = "guarded", Year = 2030, Amount = 1 });
        var reader = await _app.LimitedAsync($"GET {Cards}");
        Assert.DoesNotContain("/create", (await reader.ListAsync(Cards)).Html);
        Assert.True(IsRefused((await reader.FormAsync(Cards + "/create")).Status));
        Assert.True(IsRefused((await reader.FormAsync($"{Cards}/{cards[0].Id}/edit")).Status));

        var viewer = await _app.LimitedAsync($"GET {Cards}", $"GET {Cards}/*/edit");
        Assert.Equal(HttpStatusCode.OK, (await viewer.FormAsync($"{Cards}/{cards[0].Id}/edit")).Status);
        var (status, _, _) = await viewer.SendAsync($"{Cards}/{cards[0].Id}/edit", Least("changed"));
        Assert.True(IsRefused(status), status.ToString());
        Assert.Equal("guarded", (await _app.InLabAsync(lab => lab.Cards.SingleAsync())).Title);
    }

    [ShopTheory]
    [InlineData("999")]
    [InlineData("abc")]
    public async Task A_missing_row_is_not_found(string key)
    {
        await CardsAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await (await _app.AdminAsync()).FormAsync($"{Cards}/{key}/edit")).Status);
    }

    [ShopFact]
    public async Task A_key_of_two_columns_shows_but_does_not_change()
    {
        var url = "/admin/prices/" + Uri.EscapeDataString("1,EUR") + "/edit";
        var browser = await _app.AdminAsync();
        var page = await browser.FormAsync(url);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("disabled", Regex(page.Html, "<select [^>]*name=\"Currency\"[^>]*>"));

        var (status, _, _) = await browser.SendAsync(url, new[] { ("ProductId", "2"), ("Currency", "USD"), ("Amount", "99.5") });
        Assert.Equal(HttpStatusCode.SeeOther, status);
        var price = await _app.ShopAsync(shop => shop.Prices.AsNoTracking().SingleAsync(p => p.ProductId == 1 && p.Currency == "EUR"));
        Assert.Equal(99.5m, price.Amount);

        (status, _, _) = await browser.SendAsync("/admin/prices/create", new[] { ("ProductId", "2"), ("Currency", "USD"), ("Amount", "3") });
        Assert.Equal(HttpStatusCode.SeeOther, status);
        Assert.True(await _app.ShopAsync(shop => shop.Prices.AnyAsync(p => p.ProductId == 2 && p.Currency == "USD")));
    }

    [ShopFact]
    public async Task The_product_form_of_the_sample()
    {
        var browser = await _app.AdminAsync();
        var page = await browser.FormAsync("/admin/products/1/edit");
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains(">Variants</button>", page.Html);
        var sku = await _app.ShopAsync(shop => shop.Products.Where(p => p.Id == 1).Select(p => p.Sku).SingleAsync());
        Assert.Equal(sku + "-R", page.Value("Variants[r0].Sku"));

        var (status, _, sent) = await browser.SendAsync("/admin/products/create", new[]
        {
            ("Name", "Paper lamp"), ("Sku", "SA-1001"), ("Status", "Draft"), ("Price", "0"), ("Stock", "1"), ("Published", "true"),
        });
        Assert.Equal(Problem, status);
        Assert.Contains("This value is taken already.", sent.Problems);
        Assert.Contains("A published product needs a price.", sent.Problems);
    }

    /// <summary>The guard of SuperAdmin.Rbac sends a page to the sign-in or the "no access" page, and answers a script with 403.</summary>
    private static bool IsRefused(HttpStatusCode status) => status is HttpStatusCode.Forbidden or HttpStatusCode.Found;

    private static string Regex(string html, string pattern) => System.Text.RegularExpressions.Regex.Match(html, pattern).Value;
}

public sealed class FormTests(ShopFactory app) : FormTestsOn<ShopFactory>(app);

[NeedsServer("SA_TEST_POSTGRES")]
public sealed class PostgresFormTests(PostgresShopFactory app) : FormTestsOn<PostgresShopFactory>(app);

#if !NO_MYSQL_ORACLE
[NeedsServer("SA_TEST_MYSQL")]
public sealed class MySqlFormTests(MySqlShopFactory app) : FormTestsOn<MySqlShopFactory>(app);
#endif
