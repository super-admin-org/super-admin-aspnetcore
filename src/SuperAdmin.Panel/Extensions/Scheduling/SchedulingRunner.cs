using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SuperAdmin.Panel.Internal;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;

namespace SuperAdmin.Panel.Extensions;

/// <summary>What is kept about the last run of a task.</summary>
internal sealed record TaskRun
{
    public DateTimeOffset Started { get; init; }

    /// <summary>The admin who started it, or null for the schedule.</summary>
    public string? By { get; init; }

    public bool Running { get; init; }

    public bool Failed { get; init; }

    public long Milliseconds { get; init; }

    public string? Error { get; init; }

    public string? Output { get; init; }
}

/// <summary>Starts the tasks when they're due, one run of a task at a time, and keeps their last runs in the settings table.</summary>
internal sealed class SchedulingRunner(
    Scheduling scheduling,
    IServiceScopeFactory scopes,
    TimeProvider time,
    IHostApplicationLifetime lifetime,
    ILogger<Scheduling> logger) : BackgroundService
{
    private const string Prefix = "scheduling.";
    private const int OutputLimit = 4000;

    private readonly ConcurrentDictionary<string, Task> _running = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!scheduling.RunTasks || scheduling.Tasks.Count == 0)
        {
            return;
        }

        try
        {
            await Task.Yield();
            await EndInterruptedAsync(stoppingToken);
            var minute = Floor(time.GetUtcNow());
            while (!stoppingToken.IsCancellationRequested)
            {
                var next = minute.AddMinutes(1);
                while (next - time.GetUtcNow() is var wait && wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, time, stoppingToken);
                }

                // After a sleep of the computer the missed minutes are skipped, not made up for.
                var now = Floor(time.GetUtcNow());
                minute = now > next ? now : next;
                foreach (var task in scheduling.Tasks.Where(t => t.Schedule.Matches(minute, scheduling.TimeZone)))
                {
                    if (Start(task, null) is null)
                    {
                        logger.LogWarning("The scheduled task {Task} is due, but its last run hasn't ended yet.", task.Title);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);

        // The runs are cancelled by now, and get the rest of the shutdown time to note that.
        await Task.WhenAny(Task.WhenAll(_running.Values), Task.Delay(Timeout.Infinite, cancellationToken));
    }

    /// <summary>
    /// Starts a run in the background, or returns null when one is running in this process. The result is null when the run
    /// couldn't be made at all, which the log tells.
    /// </summary>
    public Task<TaskRun?>? Start(Scheduling.Entry task, string? by, TextWriter? echo = null, CancellationToken cancelled = default)
    {
        var turn = new TaskCompletionSource<TaskRun?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_running.TryAdd(task.Key, turn.Task))
        {
            return null;
        }

        // A run from a page must not see the request of that page, which ends before it.
        using (ExecutionContext.SuppressFlow())
        {
            _ = Task.Run(async () =>
            {
                TaskRun? run = null;
                try
                {
                    using var stopping = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping, cancelled);
                    run = await RunAsync(task, by, echo, stopping.Token);
                }
                catch (Exception error)
                {
                    logger.LogError(error, "The scheduled task {Task} couldn't be run.", task.Title);
                }
                finally
                {
                    _running.TryRemove(task.Key, out _);
                    turn.SetResult(run);
                }
            });
        }

        return turn.Task;
    }

    /// <summary>Runs a task to its end and keeps the result. The task's own error is in the result, not thrown.</summary>
    private async Task<TaskRun> RunAsync(Scheduling.Entry task, string? by, TextWriter? echo, CancellationToken stopping)
    {
        var run = new TaskRun { Started = time.GetUtcNow(), By = by, Running = true };
        await SaveAsync(task, run);
        var from = time.GetTimestamp();
        var output = new TailWriter(OutputLimit, echo);
        string? error = null;
        using var limit = new CancellationTokenSource(task.Timeout, time);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stopping, limit.Token);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await task.Run(new ScheduledTaskContext(scope.ServiceProvider, output, by, cancel.Token));
        }
        catch (Exception e) when (e is OperationCanceledException && cancel.IsCancellationRequested)
        {
            error = stopping.IsCancellationRequested
                ? "The application stopped before the run ended."
                : $"The run was stopped, because it took longer than {Took((long)task.Timeout.TotalMilliseconds)}.";
            logger.LogWarning("The scheduled task {Task} was cancelled: {Reason}", task.Title, error);
        }
        catch (Exception e)
        {
            error = TailWriter.Tail(e.ToString(), OutputLimit);
            logger.LogError(e, "The scheduled task {Task} failed.", task.Title);
        }

        run = run with
        {
            Running = false,
            Failed = error is not null,
            Error = error,
            Output = output.ToString().Trim(),
            Milliseconds = (long)time.GetElapsedTime(from).TotalMilliseconds,
        };
        await SaveAsync(task, run);
        return run;
    }

    /// <summary>The last runs by the task's key.</summary>
    public static async Task<Dictionary<string, TaskRun>> LastAsync(IServiceProvider services, Scheduling scheduling, CancellationToken ct)
    {
        var keys = scheduling.Tasks.Select(t => Prefix + t.Key).ToList();
        var db = services.GetRequiredService<SuperAdminDbContext>();
        var rows = await db.Settings.AsNoTracking().Where(s => keys.Contains(s.Key)).ToListAsync(ct);
        var runs = new Dictionary<string, TaskRun>();
        foreach (var row in rows)
        {
            try
            {
                if (JsonSerializer.Deserialize<TaskRun>(row.Value) is { } run)
                {
                    runs[row.Key[Prefix.Length..]] = run;
                }
            }
            catch (JsonException)
            {
                // Not a run: the page says that the last run isn't known.
            }
        }

        return runs;
    }

    /// <summary>A process that was killed couldn't note the end of its runs.</summary>
    private async Task EndInterruptedAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var runs = await LastAsync(scope.ServiceProvider, scheduling, ct);
            foreach (var task in scheduling.Tasks)
            {
                if (runs.TryGetValue(task.Key, out var run) && run.Running && !_running.ContainsKey(task.Key))
                {
                    await SaveAsync(task, run with { Running = false, Failed = true, Error = "The application stopped before the run ended." });
                }
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(error, "The last runs of the scheduled tasks can't be read. Has the database its Super Admin tables?");
        }
    }

    /// <summary>Keeps a run. A task must not fail because its record can't be written, so an error only goes to the log.</summary>
    private async Task SaveAsync(Scheduling.Entry task, TaskRun run)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<SuperAdminDbContext>();
                var key = Prefix + task.Key;
                var value = JsonSerializer.Serialize(run);
                var now = time.GetUtcNow().UtcDateTime;
                if (await db.Settings.FirstOrDefaultAsync(s => s.Key == key) is { } row)
                {
                    row.Value = value;
                    row.UpdatedAt = now;
                }
                else
                {
                    db.Settings.Add(new SaSetting { Key = key, Value = value, UpdatedAt = now });
                }

                await db.SaveChangesAsync();
                return;
            }
            catch (DbUpdateException) when (attempt == 1)
            {
                // Another server added the row in between: the second attempt updates it.
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "The run of the scheduled task {Task} can't be saved.", task.Title);
                return;
            }
        }
    }

    internal static string Took(long milliseconds)
    {
        var took = TimeSpan.FromMilliseconds(milliseconds);
        return took.TotalSeconds < 1 ? $"{milliseconds} ms"
            : took.TotalMinutes < 1 ? FormattableString.Invariant($"{took.TotalSeconds:0.#} s")
            : took.TotalHours < 1 ? $"{took.Minutes} min {took.Seconds} s"
            : $"{(int)took.TotalHours} h {took.Minutes} min";
    }

    private static DateTimeOffset Floor(DateTimeOffset now) => new(now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerMinute), TimeSpan.Zero);
}
