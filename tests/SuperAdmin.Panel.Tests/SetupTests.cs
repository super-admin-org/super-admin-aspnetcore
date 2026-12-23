using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Sample.Panel;
using SuperAdmin.Panel.Internal;
using SuperAdmin.Rbac.Authorization;

namespace SuperAdmin.Panel.Tests;

/// <summary>Mistakes in a grid stop the application with a message, and the parts that need no server.</summary>
public sealed class SetupTests
{
    private static readonly IModel Model = new LabDbContext(new DbContextOptionsBuilder<LabDbContext>().UseSqlite("Data Source=:memory:").Options).Model;

    private static Grid<T> Grid<T>()
        where T : class => new(Model.FindEntityType(typeof(T))!);

    public static TheoryData<string, Action<Grid<Item>>> Mistakes => new()
    {
        { "needs a title", g => g.Column(i => i.Code + "!") },
        { "can't be Sortable", g => g.Column(i => i.Code + "!", "Code").Sortable() },
        { "can't be searched", g => g.Column(i => i.Weight).Searchable() },
        { "can't be changed in the list", g => g.Column(i => i.Id).Editable() },
        { "can't be changed in the list", g => g.Column(i => i.Parent!.Code).Editable() },
        { "is not a bool", g => g.Column(i => i.Code).Switch() },
        { "needs the options of its Select", g => g.Column(i => i.Code).Select() },
        { "needs a Checkbox", g => g.Column(i => i.Scores).Editable() },
        { "does not hold a list", g => g.Column(i => i.Code).Checkbox() },
        { "needs the options of its Checkbox", g => g.Column(i => i.Scores).Checkbox() },
        { "both as Label and as Json", g => g.Column(i => i.Code).Label().Json() },
        { "is not a number", g => g.Column(i => i.Code).TotalRow() },
        { "is not a number", g => g.Column(i => i.Code).ProgressBar() },
        { "whole number", g => g.Column(i => i.Weight).Orderable() },
        { "can't hold the order", g => g.Sortable(i => i.Id) },
        { "can't hold the order", g => g.Sortable(i => i.Parent!.Rank) },
        { "is not a relationship", g => g.Include(i => i.Code) },
        { "1 to 1000 rows", g => g.PerPage(5000) },
        { "names no fields", g => g.SwitchGroup("Flags") },
        { "of the row itself", g => g.SwitchGroup("Flags", i => i.Parent!.IsRemoved) },
        { "needs Options", g => g.Filter(f => f.In(i => i.Code)) },
        { "does not fit", g => g.Filter(f => f.Between(i => i.Code)) },
        { "does not fit", g => g.Filter(f => f.Month(i => i.Weight)) },
        { "Use Where", g => g.Filter(f => f.Equal(i => i.Children.Count)) },
        { "Two filters", g => g.Filter(f => { f.Like(i => i.Code); f.Equal(i => i.Code); }) },
        { "Two tabs", g => g.Filter(f => { f.Tab("a", "A", q => q); f.Tab("a", "B", q => q); }) },
        { "The Selector", g => g.Filter(f => f.Like(i => i.Code).Selector()) },
        { "Two actions", g => { g.GridAction("a", "A", _ => null!); g.GridAction("a", "B", _ => null!); } },
        { "for row actions", g => g.BatchAction("a", "A", (_, _) => null!).When(_ => true) },
        { "is not an input", g => g.GridAction<Import>("a", "A", (_, _) => null!).Options(i => i.Kind + "x", ("a", "A")) },
        { "lowercase letters", g => g.GridAction("Do it", "A", _ => null!) },
    };

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void A_mistake_says_what_is_wrong(string message, Action<Grid<Item>> describe)
    {
        var error = Assert.ThrowsAny<Exception>(() =>
        {
            var grid = Grid<Item>();
            describe(grid);
            grid.Complete();
        });
        Assert.True(error is InvalidOperationException or ArgumentException, error.ToString());
        Assert.Contains(message, error.Message);
    }

    public static TheoryData<string, Action<Form<Item>>> FormMistakes => new()
    {
        { "can't have a Switch input", f => f.Switch(i => i.Code) },
        { "needs a property of Item itself", f => f.Text(i => i.Code.ToUpper()) },
        { "Tabs belong at the top", f => f.Tab("A", a => a.Row(r => r.Tab("B", _ => { }))) },
        { "every item at its top must be in a tab", f => { f.Tab("A", a => a.Text(i => i.Code)); f.Text(i => i.Note); } },
        { "two inputs for \"Code\"", f => { f.Text(i => i.Code); f.Textarea(i => i.Code); } },
        { "needs its choices", f => f.Select(i => i.Note) },
        { "can run scripts", f => f.File(i => i.Note).Accept("svg") },
        { "may have letters", f => f.Image(i => i.Note).Directory("../up") },
        { "can't hold", f => f.HasMany(i => i.Children, c => c.Image(x => x.Note)) },
        { "When needs an input of one value", f => f.Checkbox(i => i.Scores).Options((1, "One")).When(new List<int>(), _ => { }) },
        { "needs a relationship to one row", f => f.BelongsTo(i => i.Note, c => c) },
    };

    [Theory]
    [MemberData(nameof(FormMistakes))]
    public void A_mistake_in_a_form_says_what_is_wrong(string message, Action<Form<Item>> describe)
    {
        var error = Record.Exception(() =>
        {
            var form = new Form<Item>(Model.FindEntityType(typeof(Item)));
            describe(form);
            form.Check();
        });
        Assert.True(error is InvalidOperationException or ArgumentException, error?.ToString() ?? "no error");
        Assert.Contains(message, error!.Message);
    }

    [Fact]
    public void A_form_takes_the_inputs_of_every_kind()
    {
        var form = new Form<Card>(Model.FindEntityType(typeof(Card)));
        new CardResourceForTests().Describe(form);
        form.Check();
        Assert.Contains(form.All, i => i.Name == "VideoUrl");
        Assert.Contains("Related", form.Includes);
        Assert.Contains("Lines", form.Includes);
    }

    [Fact]
    public void Files_stay_in_their_folder()
    {
        Assert.True(FileRules.IsPanelMade("cards/" + new string('a', 32) + ".png"));
        Assert.False(FileRules.IsPanelMade("logo.png"));
        Assert.False(FileRules.IsPanelMade("../" + new string('a', 32) + ".png"));
        Assert.Equal(".png", FileRules.Allowed("A.PNG", FileRules.Images));
        Assert.Null(FileRules.Allowed("a.svg", FileRules.Files));
        Assert.Null(FileRules.Allowed("a.png.html", FileRules.Files));
        Assert.True(FileRules.LooksLike(".gif", "GIF89a.."u8));
        Assert.False(FileRules.LooksLike(".jpg", "GIF89a.."u8));
    }

    [Fact]
    public void Rows_without_a_key_can_only_be_shown()
    {
        var grid = Grid<Total>();
        grid.Complete();
        Assert.False(grid.CanDelete);
        Assert.Equal(2, grid.Columns.Count);

        var wrong = Grid<Total>();
        wrong.Column(t => t.Count).Editable();
        Assert.Contains("no primary key", Assert.Throws<InvalidOperationException>(wrong.Complete).Message);
    }

    [Theory]
    [InlineData("Posts")]
    [InlineData("posts/")]
    [InlineData("auth/users")]
    [InlineData("api")]
    [InlineData("a b")]
    public void A_wrong_slug_is_refused(string slug) =>
        Assert.Throws<ArgumentException>(() => new SuperAdminPanelOptions().Resource<PlainResource>(slug));

    [Fact]
    public void Slugs_are_used_once_and_name_the_page()
    {
        var options = new SuperAdminPanelOptions().Resource<PlainResource>("shop/order-lines");
        Assert.Equal("Order lines", options.Resources[0].Title);
        Assert.Throws<ArgumentException>(() => options.Resource<PlainResource>("shop/order-lines"));
    }

    [Fact]
    public void A_list_loads_the_relationships_that_its_columns_read()
    {
        var grid = Grid<Item>();
        grid.Column(i => i.Parent!.Parent!.Code);
        grid.Column(i => i.Children.Where(c => c.Rank > 1).Select(c => c.Parent!.Code), "Children");
        grid.Column(i => i.Children.Count, "Count");
        Assert.Equal(new[] { "Parent", "Parent.Parent", "Children", "Children.Parent" }, grid.Includes);
        Assert.Equal("Parent code", grid.Columns[0].Title);
        Assert.Null(grid.Columns[0].Read(new Item { Parent = new Item() }));
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("-1+cmd", "'-1+cmd")]
    [InlineData("@x", "'@x")]
    [InlineData("-12.5", "-12.5")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("=a,b", "\"'=a,b\"")]
    [InlineData("007", "007")]
    public void Csv_cells_run_no_formula(string value, string cell) => Assert.Equal(cell, RowExport.Csv(value));

    [Fact]
    public void Names_of_excel()
    {
        Assert.Equal(new[] { "A", "Z", "AA", "AZ", "BA", "ZZ", "AAA" }, new[] { 0, 25, 26, 51, 52, 701, 702 }.Select(RowExport.Letters));
        Assert.Equal("a b", RowExport.SheetName("a/b"));
        Assert.Equal("Sheet1", RowExport.SheetName("'?'"));
        Assert.Equal(31, RowExport.SheetName(new string('x', 40)).Length);
    }

    [Theory]
    [InlineData("javascript:alert(1)", "#")]
    [InlineData(" JavaScript:alert(1)", "#")]
    [InlineData("data:text/html,x", "#")]
    [InlineData("//example.com", "//example.com")]
    [InlineData("~/a", "/app/a")]
    [InlineData("/a", "/app/a")]
    [InlineData("a/b:c", "a/b:c")]
    [InlineData("mailto:a@b.c", "mailto:a@b.c")]
    public void Links_run_no_script(string url, string safe) => Assert.Equal(safe, ValueText.AppUrl(url, "/app"));

    [Theory]
    [InlineData("CreatedAt", "Created at")]
    [InlineData("CategoryId", "Category ID")]
    [InlineData("SKU", "SKU")]
    [InlineData("HTMLText", "HTML text")]
    [InlineData("first_name", "First name")]
    public void Titles(string name, string title) => Assert.Equal(title, ValueText.Words(name));

    [Fact]
    public void Values_come_back_as_they_were()
    {
        foreach (var value in new object[]
                 {
                     1.1, 1e300, 0.1f, 12.50m, long.MinValue, ulong.MaxValue, true, Level.High, Guid.NewGuid(), new DateOnly(2026, 2, 3), new TimeOnly(4, 5, 6),
                     new DateTime(2026, 2, 3, 4, 5, 6), new DateTimeOffset(2026, 2, 3, 4, 5, 6, TimeSpan.FromHours(6)), TimeSpan.FromMinutes(90), "text",
                 })
        {
            Assert.True(ValueText.TryParse(value.GetType(), ValueText.Write(value), out var back, out var problem), $"{value}: {problem}");
            Assert.Equal(value, back);
        }

        foreach (var (type, text) in new[] { (typeof(int), "1.5"), (typeof(byte), "300"), (typeof(double), "NaN"), (typeof(decimal), "1,5"), (typeof(Level), "3"), (typeof(int), "") })
        {
            Assert.False(ValueText.TryParse(type, text, out _, out var problem), text);
            Assert.NotEqual("", problem);
        }
    }

    /// <summary>Every kind of filter, search and order becomes SQL on every database. No server is needed for that.</summary>
    [Theory]
    [InlineData("sqlite")]
    [InlineData("sqlserver")]
    [InlineData("postgres")]
#if !NO_MYSQL_ORACLE
    [InlineData("mysql")]
    [InlineData("oracle")]
#endif
    public async Task Queries_translate(string provider)
    {
        var options = new DbContextOptionsBuilder<SqlDbContext>();
        switch (provider)
        {
            case "sqlite": options.UseSqlite("Data Source=:memory:"); break;
            case "sqlserver": options.UseSqlServer("Server=none"); break;
            case "postgres": options.UseNpgsql("Host=none"); break;
#if !NO_MYSQL_ORACLE
            case "mysql": options.UseMySQL("Server=none"); break;
            case "oracle": options.UseOracle("Data Source=none"); break;
#endif
        }

        await using var database = new SqlDbContext(options.Options);
        var grid = new Grid<Order>(database.Model.FindEntityType(typeof(Order))!);
        grid.Column(o => o.Id).Sortable().Searchable();
        grid.Column(o => o.Buyer!.Name).Sortable().Searchable();
        grid.Column(o => o.Lines.Select(l => l.Text), "Lines").SortBy(o => o.Lines.Count);
        grid.Column(o => o.At).Sortable();
        grid.Column(o => o.Amount).Sortable();
        grid.Filter(f =>
        {
            f.Like(o => o.Buyer!.Name);
            f.StartsWith(o => o.Code);
            f.EndsWith(o => o.Note);
            f.Between(o => o.At);
            f.Equal(o => o.PaidAt);
            f.NotEqual(o => o.Level);
            f.In(o => o.Kind).Options((1, "a"), (2, "b"), (3, "c"));
            f.Between(o => o.Amount);
            f.Month(o => o.SentAt);
            f.Time(o => o.ClosedAt);
            f.Group(o => o.Ref);
        });
        grid.Complete();

        var context = new PanelContext(new DefaultHttpContext(), AccessSnapshot.System);
        foreach (var query in new[]
                 {
                     "?q=5", "?q=ann&sort=Buyer.Name", "?sort=-Lines", "?sort=-At&f.At.from=2026-01-01&f.At.to=2026-01-31", "?f.Buyer.Name=a%25b_c", "?f.Code=x&f.Note=y",
                     "?f.PaidAt=2026-01-01", "?f.Level=High", "?f.Kind=1&f.Kind=3", "?f.Amount.from=1.5&f.Amount.to=9", "?f.SentAt=12", "?f.ClosedAt=10:20",
                     "?f.Ref=2f8b1c9e-0000-4000-8000-000000000001&f.Ref.how=not",
                 })
        {
            if (provider == "sqlite" && query.Contains("At", StringComparison.Ordinal) && query.Contains("sort", StringComparison.Ordinal))
            {
                continue; // SQLite can't compare or sort a DateTimeOffset
            }

            var request = new DefaultHttpContext().Request;
            request.QueryString = new QueryString(query);
            var list = new GridList<Order>(grid, database.Orders, context, new ListState(request, "/admin/orders"));
            await list.ReadAsync();
            Assert.DoesNotContain(list.Filters, f => f.Problem is not null);
            var page = GridList<Order>.WithRelationships(grid, list.Ordered(list.Rows)).Skip(20).Take(10).ToQueryString();
            Assert.Contains("SELECT", page);
            Assert.False(query.Contains("f.", StringComparison.Ordinal) && !page.Contains("WHERE", StringComparison.Ordinal), query);
            Assert.True(!query.Contains("sort=-", StringComparison.Ordinal) || page.Contains("DESC", StringComparison.Ordinal), page);
        }

        var keys = grid.Keys.Match(Enumerable.Range(1, 1000).Select(i => i.ToString()).ToList())!;
        Assert.Contains("WHERE", database.Orders.Where(keys).ToQueryString()); // a full page of checked rows
        Assert.Null(grid.Keys.Match(Enumerable.Range(1, 1001).Select(i => i.ToString()).ToList()));
    }

    /// <summary>A context for the translation of queries only. Lists of values are not in every provider.</summary>
    public sealed class SqlDbContext(DbContextOptions<SqlDbContext> options) : DbContext(options)
    {
        public DbSet<Order> Orders => Set<Order>();
    }

    public sealed class Order
    {
        public long Id { get; set; }

        public string Code { get; set; } = "";

        public string? Note { get; set; }

        public int Kind { get; set; }

        public decimal Amount { get; set; }

        public Level? Level { get; set; }

        public Guid Ref { get; set; }

        public DateTimeOffset At { get; set; }

        public DateTime? PaidAt { get; set; }

        public DateTime SentAt { get; set; }

        public DateTime? ClosedAt { get; set; }

        public Buyer? Buyer { get; set; }

        public List<Line> Lines { get; set; } = new();
    }

    public sealed class Buyer
    {
        public int Id { get; set; }

        public string Name { get; set; } = "";
    }

    public sealed class Line
    {
        public int Id { get; set; }

        public string Text { get; set; } = "";
    }
}
