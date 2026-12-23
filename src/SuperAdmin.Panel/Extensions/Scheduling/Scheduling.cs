using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SuperAdmin.Rbac;

namespace SuperAdmin.Panel.Extensions;

/// <summary>What a scheduled task gets when it runs.</summary>
public sealed class ScheduledTaskContext
{
    internal ScheduledTaskContext(IServiceProvider services, TextWriter output, string? startedBy, CancellationToken cancelled)
    {
        Services = services;
        Output = output;
        StartedBy = startedBy;
        Cancelled = cancelled;
    }

    /// <summary>The services of a scope that lives as long as the run, so a DbContext is the run's own.</summary>
    public IServiceProvider Services { get; }

    /// <summary>What the task has to say. The page shows its last 4000 characters.</summary>
    public TextWriter Output { get; }

    /// <summary>The admin who pressed Run, or null when the schedule started the task.</summary>
    public string? StartedBy { get; }

    /// <summary>Cancelled when the application stops, or when the run takes too long.</summary>
    public CancellationToken Cancelled { get; }
}

/// <summary>
/// Runs tasks on a schedule, inside the application, and lists them with their last and next runs.
/// <code>
/// builder.Services.AddSuperAdminExtension(new Scheduling()
///     .Task("Delete old carts", "0 3 * * *", async task =>
///     {
///         var db = task.Services.GetRequiredService&lt;ShopDbContext&gt;();
///         var count = await db.Carts.Where(c => c.UpdatedAt &lt; DateTime.UtcNow.AddDays(-30)).ExecuteDeleteAsync(task.Cancelled);
///         await task.Output.WriteLineAsync($"Deleted {count} carts.");
///     })
///     .AllowRun());
/// </code>
/// The tasks run while the application runs. A run that was due while it was stopped is not made up for.
/// </summary>
public sealed class Scheduling : IPanelExtension
{
    internal sealed record Entry(string Key, string Title, CronSchedule Schedule, Func<ScheduledTaskContext, Task> Run, TimeSpan Timeout);

    internal List<Entry> Tasks { get; } = new();

    internal bool CanRun { get; private set; }

    /// <summary>The zone of the schedules and of the page. Default UTC.</summary>
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Utc;

    /// <summary>
    /// Whether this process runs the tasks. With several servers, let one of them do it and set this to false on the others:
    /// otherwise each server runs every task. Their pages show the same runs, because the runs are kept in the database.
    /// </summary>
    public bool RunTasks { get; init; } = true;

    public string Name => "scheduling";

    /// <summary>Adds a task.</summary>
    /// <param name="title">The task's name on the page. It must be the only one with this name; its last run is kept under it.</param>
    /// <param name="schedule">A cron expression with five fields, such as <c>0 3 * * *</c>, or <c>@hourly</c>, <c>@daily</c>, <c>@weekly</c>, <c>@monthly</c>, <c>@yearly</c>.</param>
    /// <param name="run">The work. A run that isn't finished yet keeps the next one from starting.</param>
    /// <param name="timeout">How long a run may take before it is cancelled. Default one hour.</param>
    public Scheduling Task(string title, string schedule, Func<ScheduledTaskContext, Task> run, TimeSpan? timeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(run);
        if (Tasks.Any(t => t.Title.Equals(title, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException($"There is a task \"{title}\" already.", nameof(title));
        }

        var limit = timeout ?? TimeSpan.FromHours(1);
        if (limit <= TimeSpan.Zero || limit > TimeSpan.FromDays(7))
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "The timeout must be longer than zero and at most seven days.");
        }

        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(title.ToLowerInvariant())))[..32].ToLowerInvariant();
        Tasks.Add(new Entry(key, title, CronSchedule.Parse(schedule), run, limit));
        return this;
    }

    /// <summary>
    /// Adds a button that runs a task at once. Anyone with the permission <c>ext.scheduling</c> can then run the tasks, so give
    /// it to people you trust with them.
    /// </summary>
    public Scheduling AllowRun()
    {
        CanRun = true;
        return this;
    }

    public void ConfigureServices(IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(this);
        services.AddSingleton<SchedulingRunner>();
        services.AddHostedService(provider => provider.GetRequiredService<SchedulingRunner>());
        services.AddTransient<ISuperAdminCommand, ScheduleCommand>();
    }

    public void Register(PanelExtensionBuilder panel)
    {
        var pages = new SchedulingPages(this);
        panel.Describe("Scheduling", "Runs tasks on a schedule, and lists them with their last and next runs.");
        panel.Menu("Scheduling", "icon-clock", "scheduling");
        panel.Permission("Scheduling", "ext.scheduling", "scheduling", "scheduling/*");
        panel.Get("scheduling", pages.IndexAsync, "Scheduling");
        if (CanRun)
        {
            panel.Post("scheduling/run", pages.RunAsync);
        }

        var manual = new PageManual
        {
            Title = "Scheduling",
            English = "The tasks that the application runs on a schedule, with their last and next runs. They run while the application runs.",
            Bangla = "অ্যাপ্লিকেশন নির্ধারিত সময়ে যে কাজগুলো চালায়, তাদের শেষ ও পরের রান সহ। অ্যাপ্লিকেশন চালু থাকলে এগুলো চলে।",
            Steps =
            {
                new ManualStep("[data-manual='tasks']", "Read when each task runs, in words and as a cron expression.", "প্রতিটি কাজ কখন চলে, কথায় ও cron এক্সপ্রেশনে দেখুন।"),
                new ManualStep("[data-manual='last']", "See how the last run went. Open Output to read what the task wrote.", "শেষ রান কেমন হয়েছে দেখুন। কাজটি কী লিখেছে পড়তে Output খুলুন।"),
            },
            Docs = "scheduling",
        };
        if (CanRun)
        {
            manual.Steps.Add(new ManualStep("[data-manual='run']", "Press Run to run a task now. Reload the page for its result.", "এখনই কোনো কাজ চালাতে Run চাপুন। ফলাফল দেখতে পেজটি রিলোড করুন।"));
        }

        panel.Manual("scheduling", manual);
    }
}
