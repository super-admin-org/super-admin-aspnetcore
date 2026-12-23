using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SuperAdmin.Rbac;

namespace SuperAdmin.Panel.Extensions;

/// <summary>
/// Tools for developers:
/// <list type="bullet">
/// <item>Scaffold writes an entity class and a panel resource from a form, into the project. Only in the Development environment.</item>
/// <item>Database terminal runs SQL on the databases of the application.</item>
/// <item>Commands runs the <c>superadmin</c> commands.</item>
/// </list>
/// <code>
/// if (builder.Environment.IsDevelopment())
/// {
///     builder.Services.AddSuperAdminExtension(new Helpers());
/// }
/// </code>
/// The terminal runs any SQL and the commands can make a super admin. So whoever has the permission <c>ext.helpers</c> can do
/// everything: give it only to developers, and think twice before you install the helpers in production.
/// </summary>
public sealed class Helpers : IPanelExtension
{
    private IServiceCollection? _services;

    /// <summary>How long a query may take. Default 30 seconds.</summary>
    public TimeSpan QueryTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How many rows of a query the page shows. Default 1000.</summary>
    public int RowLimit { get; init; } = 1000;

    /// <summary>How long a command may take before the page stops it. Default one minute.</summary>
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromMinutes(1);

    public string Name => "helpers";

    public void ConfigureServices(IServiceCollection services) => _services = services;

    public void Register(PanelExtensionBuilder panel)
    {
        var scaffold = new ScaffoldPage(this);
        var database = new DatabasePage(this);
        var commands = new CommandsPage(this);
        panel.Describe("Helpers", "Tools for developers: a scaffold that writes an entity and a resource, a database terminal, and the commands.");
        panel.MenuGroup("Helpers", "icon-cogs");
        panel.SubMenu("Helpers", "Scaffold", "icon-keyboard", "helpers/scaffold");
        panel.SubMenu("Helpers", "Database terminal", "icon-database", "helpers/database");
        panel.SubMenu("Helpers", "Commands", "icon-terminal", "helpers/commands");
        panel.Permission("Helpers", "ext.helpers", "helpers/*");
        panel.Get("helpers/scaffold", scaffold.ShowAsync, "Scaffold");
        panel.Post("helpers/scaffold", scaffold.RunAsync);
        panel.Get("helpers/database", database.ShowAsync, "Database terminal");
        panel.Post("helpers/database", database.RunAsync);
        panel.Get("helpers/commands", commands.ShowAsync, "Commands");
        panel.Post("helpers/commands", commands.RunAsync);
        panel.Manual("helpers/scaffold", ScaffoldManual);
        panel.Manual("helpers/database", DatabaseManual);
        panel.Manual("helpers/commands", CommandsManual);
    }

    /// <summary>The DbContexts of the application's services, the application's own first.</summary>
    internal IReadOnlyList<Type> Contexts() =>
        (_services ?? new ServiceCollection())
            .Select(d => d.ServiceType)
            .Select(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IDbContextFactory<>) ? t.GetGenericArguments()[0] : t)
            .Where(t => typeof(DbContext).IsAssignableFrom(t) && t != typeof(DbContext) && !t.ContainsGenericParameters)
            .Distinct()
            .OrderBy(t => t.Assembly == typeof(SuperAdminOptions).Assembly)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>A DbContext of a type from <see cref="Contexts"/>. The scope owns it, except when only a factory is registered.</summary>
    internal static DbContext Open(IServiceProvider scoped, Type type)
    {
        if (scoped.GetService(type) is DbContext context)
        {
            return context;
        }

        var factory = scoped.GetRequiredService(typeof(IDbContextFactory<>).MakeGenericType(type));
        return (DbContext)typeof(IDbContextFactory<>).MakeGenericType(type).GetMethod(nameof(IDbContextFactory<DbContext>.CreateDbContext))!.Invoke(factory, null)!;
    }

    private static readonly PageManual ScaffoldManual = new()
    {
        Title = "Scaffold",
        English = "The scaffold writes an entity class and a resource of the panel for a new table. Use it on a developer's computer only: it writes files in the project.",
        Bangla = "স্ক্যাফোল্ড নতুন টেবিলের জন্য এনটিটি ক্লাস ও প্যানেলের রিসোর্স লিখে দেয়। শুধু ডেভেলপারের কম্পিউটারে ব্যবহার করুন: এটি প্রজেক্টে ফাইল লেখে।",
        Steps =
        {
            new ManualStep("#scaffold-name", "Type the entity's name, such as BlogPost.", "এনটিটির নাম লিখুন, যেমন BlogPost।"),
            new ManualStep("#scaffold-fields", "Write one field on each line: its name and its type, such as Title string.", "প্রতি লাইনে একটি ফিল্ড লিখুন: নাম ও টাইপ, যেমন Title string।"),
            new ManualStep("[data-manual='preview']", "Press Preview to read the code first.", "আগে কোড পড়তে Preview চাপুন।"),
            new ManualStep("[data-manual='write']", "Press Write files, then follow the steps that the page shows.", "Write files চাপুন, তারপর পেজে দেখানো ধাপগুলো অনুসরণ করুন।"),
        },
        Docs = "helpers-scaffold",
    };

    private static readonly PageManual DatabaseManual = new()
    {
        Title = "Database terminal",
        English = "Run SQL on a database of the application and see the rows. A change can't be undone, so read with select first.",
        Bangla = "অ্যাপ্লিকেশনের ডাটাবেসে SQL চালান এবং সারিগুলো দেখুন। পরিবর্তন ফেরানো যায় না, তাই আগে select দিয়ে পড়ুন।",
        Steps =
        {
            new ManualStep("#database-context", "Choose the database, by its DbContext.", "DbContext অনুযায়ী ডাটাবেস বেছে নিন।"),
            new ManualStep("#database-sql", "Type the SQL, such as select * from sa_users.", "SQL লিখুন, যেমন select * from sa_users।"),
            new ManualStep("[data-manual='run']", "Press Run.", "Run চাপুন।"),
            new ManualStep("[data-manual='result']", "Read the rows, or the number of rows changed.", "সারিগুলো, বা কতগুলো সারি বদলেছে তা দেখুন।"),
        },
        Docs = "helpers-database",
    };

    private static readonly PageManual CommandsManual = new()
    {
        Title = "Commands",
        English = "Run a superadmin command, such as menu --dry-run, and read what it prints.",
        Bangla = "একটি superadmin কমান্ড চালান, যেমন menu --dry-run, এবং এর আউটপুট পড়ুন।",
        Steps =
        {
            new ManualStep("[data-manual='commands']", "Press a command in the list to put it in the box.", "তালিকার কোনো কমান্ড চাপলে সেটি বক্সে বসে যায়।"),
            new ManualStep("#command", "Type or change the command and its options.", "কমান্ড ও এর অপশন লিখুন বা বদলান।"),
            new ManualStep("[data-manual='run']", "Press Run.", "Run চাপুন।"),
            new ManualStep("[data-manual='result']", "Read what the command printed.", "কমান্ড যা প্রিন্ট করেছে তা পড়ুন।"),
        },
        Docs = "helpers-commands",
    };
}
