using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Sample.Panel;
using SuperAdmin.Panel.Extensions;
using SuperAdmin.Panel.Internal;
using SuperAdmin.Rbac;
using SuperAdmin.Rbac.Data;

namespace SuperAdmin.Panel.Tests;

/// <summary>The extension API, and the pages of the three extensions that come with the package.</summary>
public sealed class ExtensionTests : IClassFixture<ExtensionShopFactory>
{
    private readonly ExtensionShopFactory _app;

    public ExtensionTests(ExtensionShopFactory app) => _app = app;

    private sealed class Inline(string name, Action<PanelExtensionBuilder> register) : IPanelExtension
    {
        public string Name => name;

        public void Register(PanelExtensionBuilder panel) => register(panel);
    }

    public static TheoryData<string, string, Action<PanelExtensionBuilder>> Mistakes => new()
    {
        { "lowercase letters", "Not a name", _ => { } },
        { "needs a title and an icon", "x", e => e.Menu("", "icon-x", "x") },
        { "MenuGroup must add first", "x", e => e.SubMenu("Tools", "X", "icon-x", "x") },
        { "has no path", "x", e => e.Permission("X", "ext.x") },
        { "has the slug", "x", e => { e.Permission("X", "ext.x", "x"); e.Permission("Y", "ext.x", "y"); } },
        { "taken by the pages of the panel", "x", e => e.Get("auth/x", _ => Task.CompletedTask) },
        { "PULL", "x", e => e.Permission("X", "ext.x", "PULL x") },
    };

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void A_mistake_in_an_extension_says_what_is_wrong(string message, string name, Action<PanelExtensionBuilder> register)
    {
        var error = Assert.Throws<InvalidOperationException>(() => new SuperAdminPanelOptions().Install(new Inline(name, register)));
        Assert.Contains(message, error.Message);
        Assert.Contains($"\"{name}\"", error.Message);
    }

    [Fact]
    public void Two_extensions_cannot_share_a_name()
    {
        var options = new SuperAdminPanelOptions();
        options.Install(new Inline("x", _ => { }));
        Assert.Contains("Two extensions", Assert.Throws<InvalidOperationException>(() => options.Install(new Inline("x", _ => { }))).Message);
    }

    [Fact]
    public async Task An_extension_adds_its_page_styles_script_menu_and_permission()
    {
        var admin = await _app.AdminAsync();
        var page = await admin.Client.GetStringAsync("/admin/backups");
        Assert.Contains("<p>Two backups</p>", page);
        Assert.Contains("/backups.css", page);
        Assert.Contains("/backups.js", page);
        Assert.Contains("raw", await admin.Client.GetStringAsync("/admin/backups-raw"));

        // Another test may have imported it by the command.
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>();
        await db.Menus.Where(m => m.Title == "Backups").ExecuteDeleteAsync();
        await db.Menus.Where(m => m.Title == "Safety").ExecuteDeleteAsync();
        await db.Permissions.Where(p => p.Slug == "ext.backups").ExecuteDeleteAsync();

        var list = await admin.Client.GetStringAsync("/admin/extensions");
        Assert.Contains("Copies of the database.", list);
        Assert.Contains("3 missing", list);

        var token = (await admin.FormAsync("/admin/extensions")).Token;
        var import = await admin.PostWithTokenAsync("/admin/extensions/backups/import", token);
        Assert.Equal(HttpStatusCode.SeeOther, import.Status);

        var group = await db.Menus.SingleAsync(m => m.Title == "Safety");
        Assert.Null(group.Url);
        Assert.Equal(group.Id, (await db.Menus.SingleAsync(m => m.Title == "Backups" && m.ParentId != null)).ParentId);
        Assert.Equal(1, await db.Permissions.CountAsync(p => p.Slug == "ext.backups"));

        // A second import adds nothing.
        await admin.PostWithTokenAsync("/admin/extensions/backups/import", token);
        Assert.Equal(1, await db.Menus.CountAsync(m => m.Title == "Safety"));
        Assert.Contains("exist already", await admin.Client.GetStringAsync("/admin/extensions"));
    }

    [Fact]
    public async Task The_pages_need_the_permission_and_the_token()
    {
        var reader = await _app.LimitedAsync("GET /admin/scheduling");
        var page = await reader.Client.GetAsync("/admin/scheduling");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.DoesNotContain("scheduling/run", await page.Content.ReadAsStringAsync());
        Assert.Contains("denied", (await reader.Client.GetAsync("/admin/helpers/database")).Headers.Location!.OriginalString);
        Assert.Contains("denied", (await reader.Client.GetAsync("/admin/logs")).Headers.Location!.OriginalString);

        var admin = await _app.AdminAsync();
        foreach (var url in new[] { "/admin/helpers/database", "/admin/helpers/commands", "/admin/helpers/scaffold", "/admin/scheduling/run", "/admin/extensions/backups/import" })
        {
            var answer = await admin.Client.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string> { ["sql"] = "select 1" }));
            Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        }
    }

    [Fact]
    public async Task The_command_lists_and_imports()
    {
        var (code, output) = await CommandAsync("extensions");
        Assert.Equal(0, code);
        Assert.Contains("log-viewer", output);
        Assert.Contains("helpers", output);
        (code, output) = await CommandAsync("extensions", "--import");
        Assert.Equal(0, code);
        Assert.Contains("superadmin: helpers:", output);
        Assert.DoesNotContain("missing", (await CommandAsync("extensions")).Output);

        (code, output) = await CommandAsync("no-such-thing");
        Assert.Equal(2, code);
        Assert.Contains("Usage: superadmin", output);
        (code, output) = await CommandAsync("create-user", "--user", "nobody");
        Assert.Equal(1, code);
        Assert.Contains("needs a password", output);
    }

    private async Task<(int Code, string Output)> CommandAsync(params string[] words)
    {
        var output = new StringWriter();
        var code = await Microsoft.AspNetCore.Builder.SuperAdminApplicationExtensions.RunSuperAdminCommandAsync(_app.Services, words, output, output);
        return (code, output.ToString());
    }

    // The log viewer.

    private string Log(string name, string text)
    {
        var folder = Path.Combine(_app.Project, "logs");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public async Task The_log_viewer_reads_sums_up_downloads_and_deletes()
    {
        var path = Log("old.log", """
            2026-12-20 10:00:00.000 +00:00 [INF] Shop: Started <b>fast</b>
            2026-12-20 10:01:00.000 +00:00 [ERR] Shop.Orders: Order 17 failed
            Npgsql.PostgresException (0x80004005): 42P01: relation "orders" does not exist
               at Npgsql.Internal.NpgsqlConnector.ReadMessage()
               at Shop.Orders.OrderService.SaveAsync(Order order) in C:\shop\OrderService.cs:line 42
            2026-12-20 10:02:00.000 +00:00 [ERR] Shop.Orders: Order 18 failed
            Npgsql.PostgresException (0x80004005): 42P01: relation "orders" does not exist
               at Shop.Orders.OrderService.SaveAsync(Order order) in C:\shop\OrderService.cs:line 42

            """);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-3));
        Log("newest.log", "2026-12-23 10:00:00.000 +00:00 [INF] Shop: Hello\n");
        File.SetLastWriteTimeUtc(Path.Combine(_app.Project, "logs", "newest.log"), DateTime.UtcNow.AddMinutes(5));

        var admin = await _app.AdminAsync();
        Assert.Contains("Hello", await admin.Client.GetStringAsync("/admin/logs"));
        var page = await admin.Client.GetStringAsync("/admin/logs/old.log");
        Assert.Contains("&lt;b&gt;fast&lt;/b&gt;", page);
        Assert.Contains("data-manual=\"summary\"", page);
        Assert.Contains("OrderService.cs:line 42", page);
        Assert.Contains(">2×<", page);
        Assert.Contains("migrations", page);

        var filtered = await admin.Client.GetStringAsync("/admin/logs/old.log?level=information");
        Assert.DoesNotContain("Order 18 failed", filtered[filtered.IndexOf("id=\"entries\"", StringComparison.Ordinal)..]);
        Assert.Contains("No entries match", await admin.Client.GetStringAsync("/admin/logs/old.log?q=nothing-like-it"));
        Assert.StartsWith("2026-12-20", await admin.Client.GetStringAsync("/admin/logs/old.log/download"));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Client.GetAsync("/admin/logs/..%2Fsa.db")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Client.GetAsync("/admin/logs/none.log")).StatusCode);

        var token = (await admin.FormAsync("/admin/logs/old.log")).Token;
        Assert.Equal(HttpStatusCode.SeeOther, (await admin.PostWithTokenAsync("/admin/logs/old.log/delete", token)).Status);
        Assert.False(File.Exists(path));
        Assert.Equal(HttpStatusCode.SeeOther, (await admin.PostWithTokenAsync("/admin/logs/newest.log/delete", token)).Status);
        Assert.Equal(0, new FileInfo(Path.Combine(_app.Project, "logs", "newest.log")).Length);
        File.Delete(Path.Combine(_app.Project, "logs", "newest.log"));
    }

    [Fact]
    public async Task The_file_logger_writes_what_the_log_viewer_reads()
    {
        var folder = Directory.CreateTempSubdirectory("sa-log-").FullName;
        try
        {
            var services = new ServiceCollection().AddSingleton<IHostEnvironment>(new TestEnvironment(folder))
                .AddLogging(l => l.AddSuperAdminFile(o => o.FileName = "shop"));
            await using (var provider = services.BuildServiceProvider())
            {
                var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("Shop.Orders");
                logger.LogError(new InvalidOperationException("no stock"), "Order {Id} failed\nbadly", 17);
                logger.LogDebug("hidden");
                logger.LogWarning("Slow");
            }

            var file = Assert.Single(Directory.GetFiles(Path.Combine(folder, "logs")));
            Assert.StartsWith("shop-", Path.GetFileName(file));
            var page = LogReader.Read(file, -1, "", "");
            Assert.Equal(["warning", "error"], page.Entries.Select(e => e.Level));
            Assert.Equal("Shop.Orders", page.Entries[1].Category);
            Assert.Contains("Order 17 failed", page.Entries[1].Message);
            Assert.Contains("no stock", page.Entries[1].Details.ToString());
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    public static TheoryData<string, string, string?, string> Formats => new()
    {
        { "2026-12-20 10:01:00.000 +06:00 [ERR] Order failed", "error", null, "Order failed" },
        { """{"@t":"2026-12-20T10:01:00Z","@l":"Warning","@m":"Slow","SourceContext":"Shop"}""", "warning", "Shop", "Slow" },
        { "2026-12-20 10:01:00.1234|FATAL|Shop.Orders|Order failed", "critical", "Shop.Orders", "Order failed" },
        { "fail: Shop.Orders[0]\n      Order failed", "error", "Shop.Orders", "Order failed" },
    };

    [Theory]
    [MemberData(nameof(Formats))]
    public void The_log_viewer_knows_the_usual_formats(string text, string level, string? category, string message)
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, text + "\n");
            var entry = Assert.Single(LogReader.Read(file, -1, "", "").Entries);
            Assert.Equal(level, entry.Level);
            Assert.Equal(category, entry.Category);
            Assert.Contains(message, entry.Message + entry.Details);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void The_log_viewer_pages_through_a_long_file_without_losing_an_entry()
    {
        var file = Path.GetTempFileName();
        try
        {
            var text = new StringBuilder();
            for (var i = 0; i < 6000; i++)
            {
                text.Append("2026-12-20 10:00:00.000 +00:00 [").Append(i % 100 == 0 ? "ERR" : "INF").Append("] Shop: Entry ").Append(i).Append(" ব ").Append('x', i % 200).Append('\n');
            }

            File.WriteAllText(file, text.ToString());
            var seen = new List<string>();
            long before = -1;
            do
            {
                var page = LogReader.Read(file, before, "", "");
                seen.AddRange(page.Entries.Select(e => Regex.Match(e.Message, @"Entry (\d+)").Groups[1].Value));
                before = page.Next;
            }
            while (before > 0);
            Assert.Equal(Enumerable.Range(0, 6000).Reverse().Select(i => i.ToString()), seen);

            var errors = LogReader.Read(file, -1, "error", "");
            Assert.Equal(50, errors.Entries.Count);
            Assert.All(errors.Entries, e => Assert.Equal("error", e.Level));
            Assert.Equal(["Entry 4321"], LogReader.Read(file, -1, "", "entry 4321").Entries.Select(e => Regex.Match(e.Message, @"Entry \d+").Value));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Advice_of_the_application_comes_first()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "2026-12-20 10:00:00.000 +00:00 [ERR] Shop: The courier API timed out\n2026-12-20 10:00:00.000 +00:00 [ERR] Shop: Whatever 1\n2026-12-20 10:00:00.000 +00:00 [ERR] Shop: Whatever 2\n");
            var own = new LogFix { Title = "The courier doesn't answer" };
            var summary = new LogAnalyzer([(new Regex("courier", RegexOptions.IgnoreCase), own)]).Summarize(file);
            Assert.Equal(3, summary.Total);
            Assert.Equal(2, summary.IssueCount);
            Assert.Same(own, summary.Issues.Single(i => i.Latest.Message.Contains("courier")).Fix);
            Assert.Equal(2, summary.Issues.Single(i => i.Latest.Message.Contains("Whatever")).Count);
        }
        finally
        {
            File.Delete(file);
        }
    }

    // Scheduling.

    [Theory]
    [InlineData("* * * * *", "2026-12-23T10:15:30Z", "2026-12-23T10:16:00Z", "Every minute")]
    [InlineData("*/15 * * * *", "2026-12-23T10:15:00Z", "2026-12-23T10:30:00Z", "Every 15 minutes")]
    [InlineData("0 3 * * *", "2026-12-23T10:15:00Z", "2026-12-24T03:00:00Z", "Every day at 03:00")]
    [InlineData("30 8,20 * * *", "2026-12-23T10:15:00Z", "2026-12-23T20:30:00Z", "Every day at 08:30 and 20:30")]
    [InlineData("0 9 * * mon-fri", "2026-12-25T10:00:00Z", "2026-12-28T09:00:00Z", "On weekdays at 09:00")]
    [InlineData("0 9 * * 7", "2026-12-23T10:00:00Z", "2026-12-27T09:00:00Z", "Every Sunday at 09:00")]
    [InlineData("0 0 13 * fri", "2026-12-23T10:00:00Z", "2026-12-25T00:00:00Z", "")]
    [InlineData("0 0 29 2 *", "2026-12-23T10:00:00Z", "2028-02-29T00:00:00Z", "On day 29 of February at 00:00")]
    [InlineData("0 0 1 jan,jul *", "2026-12-23T10:00:00Z", "2027-01-01T00:00:00Z", "On day 1 of January and July at 00:00")]
    [InlineData("5 */6 * * *", "2026-12-23T10:00:00Z", "2026-12-23T12:05:00Z", "Every 6 hours at minute 5")]
    [InlineData("10-20/5 4 * * *", "2026-12-23T04:11:00Z", "2026-12-23T04:15:00Z", "")]
    [InlineData("@monthly", "2026-12-23T10:00:00Z", "2027-01-01T00:00:00Z", "On day 1 of every month at 00:00")]
    public void Cron_expressions_have_a_next_run_and_words(string cron, string after, string next, string words)
    {
        var schedule = CronSchedule.Parse(cron);
        Assert.Equal(DateTimeOffset.Parse(next), schedule.Next(DateTimeOffset.Parse(after), TimeZoneInfo.Utc));
        Assert.True(schedule.Matches(DateTimeOffset.Parse(next), TimeZoneInfo.Utc));
        Assert.Equal(words, schedule.Words());
    }

    [Theory]
    [InlineData("* * * *")]
    [InlineData("60 * * * *")]
    [InlineData("* * 0 * *")]
    [InlineData("*/0 * * * *")]
    [InlineData("*/99999999999 * * * *")]
    [InlineData("5-1 * * * *")]
    [InlineData("* * * foo *")]
    [InlineData("@often")]
    [InlineData("1,,2 * * * *")]
    public void A_wrong_cron_expression_says_so(string cron) =>
        Assert.Contains(cron, Assert.Throws<ArgumentException>(() => new Scheduling().Task("x", cron, _ => Task.CompletedTask)).Message);

    [Fact]
    public void A_schedule_follows_the_clock_of_its_zone()
    {
        Assert.Null(CronSchedule.Parse("0 0 31 2 *").Next(DateTimeOffset.UtcNow, TimeZoneInfo.Utc));

        // Berlin: the clock skips 02:00 to 03:00 on 2026-03-29, and shows it twice on 2026-10-25.
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var schedule = CronSchedule.Parse("30 2 * * *");
        Assert.Equal(DateTimeOffset.Parse("2026-03-30T00:30:00Z"), schedule.Next(DateTimeOffset.Parse("2026-03-28T12:00:00Z"), berlin));
        var first = DateTimeOffset.Parse("2026-10-25T00:30:00Z");
        Assert.Equal(first, schedule.Next(DateTimeOffset.Parse("2026-10-24T12:00:00Z"), berlin));
        Assert.Equal(DateTimeOffset.Parse("2026-10-26T01:30:00Z"), schedule.Next(first, berlin));
    }

    [Fact]
    public async Task A_task_runs_on_schedule_and_the_page_shows_its_run()
    {
        // A scheduler of the test's own, whose clock shows a second before a full minute. Its task has the name of one of the application,
        // whose last run it so replaces. The run before was cut off.
        var admin = await _app.AdminAsync();
        var ticked = new TaskCompletionSource();
        var scheduling = new Scheduling().Task("Tick", "* * * * *", async task =>
        {
            await task.Output.WriteLineAsync("tick tock");
            ticked.TrySetResult();
        }).Task("Cut off", "0 0 1 1 *", _ => Task.CompletedTask);
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>();
            db.Settings.Add(new() { Key = "scheduling." + scheduling.Tasks[1].Key, Value = """{"Started":"2026-12-23T10:00:00+00:00","Running":true}""", UpdatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        using var runner = new SchedulingRunner(scheduling, _app.Services.GetRequiredService<IServiceScopeFactory>(), new ShiftedClock(),
            _app.Services.GetRequiredService<IHostApplicationLifetime>(), NullLogger<Scheduling>.Instance);
        await runner.StartAsync(default);
        // A busy computer may start the scheduler after the full minute. The task then runs at the next one.
        await ticked.Task.WaitAsync(TimeSpan.FromSeconds(90));
        await runner.StopAsync(default);

        var page = await UntilAsync(admin, "/admin/scheduling", "tick tock");
        Assert.Contains("by the schedule", page);
        Assert.Contains("The application stopped before the run ended.", page);
        Assert.Contains("Find empty shelves", page);
        Assert.Contains("On weekdays at 08:30", page);
    }

    [Fact]
    public async Task An_admin_runs_a_task_and_sees_its_error()
    {
        var admin = await _app.AdminAsync();
        await RunAsync(admin, "Count the stock");
        var page = await UntilAsync(admin, "/admin/scheduling", "pieces in stock");
        Assert.Contains("by admin", page);

        await RunAsync(admin, "Broken");
        page = await UntilAsync(admin, "/admin/scheduling", "out of paper");
        Assert.Contains(">Failed<", page);
        Assert.Contains("before the error", page);

        // A run that hasn't ended keeps a second one from starting.
        await RunAsync(admin, "Slow");
        await UntilAsync(admin, "/admin/scheduling", ">Running<");
        await RunAsync(admin, "Slow");
        Assert.Contains("Slow is running already", await admin.Client.GetStringAsync("/admin/scheduling"));
        _app.SlowEnds.SetResult();
        await UntilAsync(admin, "/admin/scheduling", "slow is done");

        await RunAsync(admin, "Endless");
        Assert.Contains("took longer than 200 ms", WebUtility.HtmlDecode(await UntilAsync(admin, "/admin/scheduling", "took longer")));

        var (code, output) = await CommandAsync("schedule");
        Assert.Equal(0, code);
        Assert.Contains("Count the stock", output);
        (code, output) = await CommandAsync("schedule", "run", "count the stock");
        Assert.Equal(0, code);
        Assert.Contains("pieces in stock", output);
        (code, output) = await CommandAsync("schedule", "run", "Broken");
        Assert.Equal(1, code);
        Assert.Contains("out of paper", output);
        Assert.Equal(1, (await CommandAsync("schedule", "run", "Nothing")).Code);
    }

    private sealed class ShiftedClock : TimeProvider
    {
        private readonly TimeSpan _shift = TimeSpan.FromSeconds(59 - DateTime.UtcNow.Second);

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + _shift;
    }

    private static async Task RunAsync(Browser admin, string title)
    {
        var page = await admin.FormAsync("/admin/scheduling");
        var key = Regex.Match(page.Html, Regex.Escape($"Run &quot;{title}&quot; now?") + ".*?name=\"task\" value=\"([0-9a-f]+)\"").Groups[1].Value;
        Assert.NotEqual("", key);
        Assert.Equal(HttpStatusCode.SeeOther, (await admin.PostWithTokenAsync("/admin/scheduling/run", page.Token, ("task", key))).Status);
    }

    private static async Task<string> UntilAsync(Browser admin, string url, string text)
    {
        var html = "";
        for (var i = 0; i < 100; i++)
        {
            html = await admin.Client.GetStringAsync(url);
            if (html.Contains(text))
            {
                return html;
            }

            await Task.Delay(100);
        }

        Assert.Fail($"{url} never showed \"{text}\": {html[(html.IndexOf("<main", StringComparison.Ordinal) + 1)..]}");
        return html;
    }

    // The helpers.

    [Fact]
    public async Task The_commands_page_runs_a_command()
    {
        var admin = await _app.AdminAsync();
        var page = await admin.Client.GetStringAsync("/admin/helpers/commands?command=menu");
        Assert.Contains("value=\"menu\"", page);
        Assert.Contains("?command=make-resource\">make-resource</a>", page);
        Assert.Contains("?command=seed-admin\">seed-admin</a>", page);

        async Task<string> Run(string line) => (await admin.SendAsync("/admin/helpers/commands", [("command", line)])).Page.Html;
        Assert.Contains("class=\"badge text-bg-success\">OK", await Run("superadmin template"));
        Assert.Contains("Exit code 1", await Run("schedule run \"No such task\""));
        Assert.Contains("There is no scheduled task &quot;No such task&quot;", await Run("schedule run \"No such task\""));
        Assert.Contains("Exit code 2", await Run("nonsense"));
        Assert.Contains("quote isn", await Run("schedule run \"x"));
        Assert.Contains("ProductResource", await Run("make-resource Product --print"));
        Assert.Contains("needs a password", await Run("seed-admin --user second"));

        // It knows the application's endpoints, so it finds the pages that the menu lacks.
        Assert.Contains("class=\"badge text-bg-success\">OK", await Run("menu --dry-run"));
    }

    [Fact]
    public void A_command_line_splits_as_in_a_shell()
    {
        Assert.Equal(["a", "b c", "d'e", ""], CommandsPage.Split(" a 'b c'  \"d'e\" '' "));
        Assert.Null(CommandsPage.Split("a 'b"));
    }

    [Fact]
    public async Task The_scaffold_writes_an_entity_and_its_resource()
    {
        var admin = await _app.AdminAsync();
        async Task<string> Send(string action, params (string, string)[] values) =>
            WebUtility.HtmlDecode((await admin.SendAsync("/admin/helpers/scaffold", [("context", "Sample.Panel.ShopDbContext"), ("key", "int"), ("action", action), .. values])).Page.Html);

        const string Fields = "Title string\r\nBody text?\r\nPrice: decimal\r\nIsPublished bool\r\nDay DateOnly?";
        Assert.Contains("name of a class", await Send("preview", ("name", "blog post"), ("fields", Fields)));
        Assert.Contains("has an entity Product already", await Send("preview", ("name", "Product"), ("fields", Fields)));
        Assert.Contains("has the type \"money\"", await Send("preview", ("name", "BlogPost"), ("fields", "Price money")));
        Assert.Contains("There is a field Title already", await Send("preview", ("name", "BlogPost"), ("fields", "Title string\nTitle string")));
        Assert.Contains("at least one field", await Send("preview", ("name", "BlogPost"), ("fields", " ")));
        Assert.Contains("can't be the name of a field", await Send("preview", ("name", "BlogPost"), ("fields", "x;y string")));

        var preview = await Send("preview", ("name", "BlogPost"), ("table", "blog_posts"), ("fields", Fields), ("stamps", "1"));
        Assert.Contains("public class BlogPost", preview);
        Assert.False(Directory.Exists(Path.Combine(_app.Project, "Models")));

        var page = await Send("write", ("name", "BlogPost"), ("table", "blog_posts"), ("fields", Fields), ("stamps", "1"));
        Assert.Contains("public DbSet<BlogPost> BlogPosts => Set<BlogPost>();", page);
        Assert.Contains("dotnet ef migrations add AddBlogPosts", page);
        var entity = await File.ReadAllTextAsync(Path.Combine(_app.Project, "Models", "BlogPost.cs"));
        Assert.Contains("[Table(\"blog_posts\")]", entity);
        Assert.Contains("public string Title { get; set; } = \"\";", entity);
        Assert.Contains("public string? Body { get; set; }", entity);
        Assert.Contains("[Precision(18, 2)]", entity);
        var resource = await File.ReadAllTextAsync(Path.Combine(_app.Project, "Admin", "BlogPostResource.cs"));
        Assert.Contains("class BlogPostResource : Resource<BlogPost, ShopDbContext>", resource);
        Assert.Contains("form.Textarea(b => b.Body)", resource);
        Assert.Contains("form.Date(b => b.Day)", resource);
        Assert.Contains("grid.Column(b => b.IsPublished).Sortable().Switch()", resource);

        Assert.Contains("exists already", await Send("write", ("name", "BlogPost"), ("fields", Fields)));
        Assert.Contains("Wrote", await Send("write", ("name", "BlogPost"), ("fields", Fields), ("overwrite", "1")));
    }
}

/// <summary>The sample shop with an extension of its own and tasks for the tests.</summary>
public sealed class ExtensionShopFactory : ShopFactory
{
    public TaskCompletionSource SlowEnds { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Backups : IPanelExtension
    {
        public string Name => "backups";

        public void Register(PanelExtensionBuilder panel)
        {
            panel.Describe("Backups", "Copies of the database.");
            panel.MenuGroup("Safety", "icon-cogs").SubMenu("Safety", "Backups", "icon-database", "backups");
            panel.Permission("Backups", "ext.backups", "backups", "GET backups/*");
            panel.Get("backups", c => PanelResponse.ShowAsync(c, "Backups", "<p>Two backups</p>"), "Backups");
            panel.Endpoints((endpoints, basePath) => Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions.MapGet(endpoints, basePath + "/backups-raw", () => "raw"));
            panel.Stylesheet("/backups.css").Script("/backups.js");
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddSuperAdminExtension(new Backups());
            var scheduling = (Scheduling)services.Single(d => d.ServiceType == typeof(Scheduling)).ImplementationInstance!;
            scheduling.Task("Tick", "0 0 1 1 *", _ => Task.CompletedTask).Task("Cut off", "0 0 1 1 *", _ => Task.CompletedTask);
            scheduling.Task("Broken", "0 0 1 1 *", async task =>
            {
                await task.Output.WriteLineAsync("before the error");
                throw new InvalidOperationException("out of paper");
            });
            scheduling.Task("Slow", "0 0 1 1 *", async task =>
            {
                await SlowEnds.Task;
                await task.Output.WriteLineAsync("slow is done");
            });
            scheduling.Task("Endless", "0 0 1 1 *", task => Task.Delay(Timeout.Infinite, task.Cancelled), TimeSpan.FromMilliseconds(200));
        });
    }
}

/// <summary>The database terminal of the helpers, on each database server.</summary>
public abstract class TerminalTestsOn<TFactory>(TFactory app) : IClassFixture<TFactory>
    where TFactory : ShopFactory
{
    private static async Task<string> SqlAsync(Browser admin, string sql, string context = "Sample.Panel.ShopDbContext") =>
        (await admin.SendAsync("/admin/helpers/database", [("context", context), ("sql", sql)])).Page.Html;

    [ShopFact]
    public async Task The_database_terminal_shows_rows_changes_and_errors()
    {
        var admin = await app.AdminAsync();
        var form = await admin.Client.GetStringAsync("/admin/helpers/database");
        Assert.True(form.IndexOf(">ShopDbContext<", StringComparison.Ordinal) < form.IndexOf(">SuperAdminDbContext<", StringComparison.Ordinal));

        var page = await SqlAsync(admin, "select 1 as one, null as nil, '<b>' as html");
        Assert.Contains(">one</th>", page);
        Assert.Contains(">NULL</span>", page);
        Assert.Contains("&lt;b&gt;</td>", page);
        Assert.Contains(">1 row <", page);

        Assert.Contains("Row 1</h3>", await SqlAsync(admin, "select 1 as one\\G"));
        Assert.Contains("alert-danger", await SqlAsync(admin, "select * from no_such_table"));
        Assert.Contains("Choose a database", await SqlAsync(admin, "select 1", "System.String"));
        Assert.Contains("admin", await SqlAsync(admin, "select * from sa_users", "SuperAdmin.Rbac.Data.SuperAdminDbContext"));

        Assert.Contains("role=\"status\" data-manual=\"result\"", await SqlAsync(admin, "create table helper_test (id int, name varchar(20))"));
        Assert.Contains("2 rows changed", await SqlAsync(admin, "insert into helper_test values (1, 'a'), (2, 'b')"));

        // The first rows show, and the statements after them still run.
        Assert.Contains(">a</td>", await SqlAsync(admin, "select * from helper_test order by id; delete from helper_test where id = 1"));
        Assert.DoesNotContain(">a</td>", await SqlAsync(admin, "select * from helper_test"));
        await SqlAsync(admin, "drop table helper_test");
        Assert.Contains("The first 1000 rows", await SqlAsync(admin, $"with d as ({string.Join(" union all ", Enumerable.Range(0, 11).Select(i => $"select {i} as n"))}) select a.n from d a, d b, d c"));
    }
}

public sealed class TerminalTests(ShopFactory app) : TerminalTestsOn<ShopFactory>(app);

[NeedsServer("SA_TEST_POSTGRES")]
public sealed class PostgresTerminalTests(PostgresShopFactory app) : TerminalTestsOn<PostgresShopFactory>(app);

#if !NO_MYSQL_ORACLE
[NeedsServer("SA_TEST_MYSQL")]
public sealed class MySqlTerminalTests(MySqlShopFactory app) : TerminalTestsOn<MySqlShopFactory>(app);
#endif
