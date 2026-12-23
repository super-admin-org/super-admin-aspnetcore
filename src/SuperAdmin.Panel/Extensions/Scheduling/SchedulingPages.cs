using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Builder;
using SuperAdmin.Rbac;

namespace SuperAdmin.Panel.Extensions;

/// <summary>The page of the scheduled tasks.</summary>
internal sealed class SchedulingPages(Scheduling scheduling)
{
    public async Task IndexAsync(PanelContext context)
    {
        var now = context.Get<TimeProvider>().GetUtcNow();
        var runs = await SchedulingRunner.LastAsync(context.Services, scheduling, context.Cancelled);
        var canRun = scheduling.CanRun && await context.CanAsync("scheduling/run", "POST");
        var html = new StringBuilder();
        if (!scheduling.RunTasks)
        {
            html.Append("<div class=\"alert alert-info\" role=\"status\">This server doesn't run the tasks on schedule, because <code>RunTasks</code> is false. The runs of the server that does show here too.</div>");
        }

        html.Append("<div class=\"card\"><div class=\"card-header\">Tasks <span class=\"text-body-secondary\">(").Append(scheduling.Tasks.Count)
            .Append(")</span><div class=\"small text-body-secondary\">Times are in ").Append(E(scheduling.TimeZone.Id))
            .Append(". The tasks run while the application runs.</div></div><div class=\"table-responsive sa-table-wrap\"><table class=\"table align-middle mb-0\" data-manual=\"tasks\">")
            .Append("<thead><tr><th scope=\"col\">Task</th><th scope=\"col\">Schedule</th><th scope=\"col\">Next run</th><th scope=\"col\" data-manual=\"last\">Last run</th>");
        if (canRun)
        {
            html.Append("<th scope=\"col\" class=\"text-end\">Actions</th>");
        }

        html.Append("</tr></thead><tbody>");
        foreach (var task in scheduling.Tasks)
        {
            var words = task.Schedule.Words();
            html.Append("<tr><td class=\"fw-medium text-break\">").Append(E(task.Title)).Append("</td><td><code class=\"text-nowrap\">").Append(E(task.Schedule.Expression)).Append("</code>");
            if (words.Length > 0)
            {
                html.Append("<div class=\"small text-body-secondary\">").Append(E(words)).Append("</div>");
            }

            html.Append("</td><td class=\"text-nowrap\">");
            if (task.Schedule.Next(now, scheduling.TimeZone) is { } next)
            {
                html.Append(next.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append("<div class=\"small text-body-secondary\">").Append(Until(next - now)).Append("</div>");
            }
            else
            {
                html.Append("Never");
            }

            html.Append("</td><td>");
            Last(html, runs.GetValueOrDefault(task.Key), task, now);
            html.Append("</td>");
            if (canRun)
            {
                html.Append("<td class=\"text-end\"><form method=\"post\" action=\"").Append(E(context.Url("scheduling/run"))).Append("\" data-confirm=\"")
                    .Append(E($"Run \"{task.Title}\" now?")).Append("\">").Append(context.AntiforgeryField())
                    .Append("<input type=\"hidden\" name=\"task\" value=\"").Append(task.Key)
                    .Append("\" /><button type=\"submit\" class=\"btn btn-sm btn-primary text-nowrap\" data-manual=\"run\"><i class=\"icon-play\"></i> Run</button></form></td>");
            }

            html.Append("</tr>");
        }

        if (scheduling.Tasks.Count == 0)
        {
            html.Append("<tr><td colspan=\"5\" class=\"text-center text-body-secondary py-4\">No scheduled tasks. Add them in Program.cs with <code>new Scheduling().Task(\"...\", \"0 3 * * *\", async task => { ... })</code>.</td></tr>");
        }

        html.Append("</tbody></table></div></div>");
        await PanelResponse.ShowAsync(context, "Scheduling", html.ToString());
    }

    public async Task RunAsync(PanelContext context)
    {
        var form = await context.Http.Request.ReadFormAsync(context.Cancelled);
        var key = form["task"].ToString();
        if (scheduling.Tasks.FirstOrDefault(t => t.Key == key) is not { } task)
        {
            await PanelResponse.NotFoundAsync(context, "There is no such task.");
            return;
        }

        // Another server may be running it: the record tells, as long as it isn't older than a run can be.
        var last = (await SchedulingRunner.LastAsync(context.Services, scheduling, context.Cancelled)).GetValueOrDefault(key);
        var busy = last is { Running: true } && !IsLost(last, task, context.Get<TimeProvider>().GetUtcNow());
        if (busy || context.Get<SchedulingRunner>().Start(task, context.User.UserName) is null)
        {
            PanelResponse.Redirect(context, "scheduling", $"{task.Title} is running already.", isError: true);
            return;
        }

        PanelResponse.Redirect(context, "scheduling", $"Started {task.Title}. Reload the page for its result.");
    }

    /// <summary>Whether the run should have ended: its process was killed.</summary>
    private static bool IsLost(TaskRun run, Scheduling.Entry task, DateTimeOffset now) => run.Started + task.Timeout + TimeSpan.FromMinutes(1) < now;

    private void Last(StringBuilder html, TaskRun? run, Scheduling.Entry task, DateTimeOffset now)
    {
        if (run is null)
        {
            html.Append("<span class=\"text-body-secondary\">Not known</span>");
            return;
        }

        var lost = run.Running && IsLost(run, task, now);
        var (badge, word) = lost ? ("text-bg-warning", "Not finished")
            : run.Running ? ("text-bg-info", "Running")
            : run.Failed ? ("text-bg-danger", "Failed")
            : ("text-bg-success", "OK");
        html.Append("<div class=\"text-nowrap\"><span class=\"badge ").Append(badge).Append("\">").Append(word).Append("</span> ")
            .Append(TimeZoneInfo.ConvertTime(run.Started, scheduling.TimeZone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
            .Append("</div><div class=\"small text-body-secondary\">by ").Append(E(run.By ?? "the schedule"));
        if (!run.Running)
        {
            html.Append(" · ").Append(SchedulingRunner.Took(run.Milliseconds));
        }

        html.Append("</div>");
        if (string.IsNullOrEmpty(run.Error) && string.IsNullOrEmpty(run.Output))
        {
            return;
        }

        html.Append("<details class=\"mt-1\"><summary class=\"small\">Output</summary>");
        if (!string.IsNullOrEmpty(run.Error))
        {
            html.Append("<pre class=\"small text-danger mb-1 sa-log-pre\">").Append(E(run.Error)).Append("</pre>");
        }

        if (!string.IsNullOrEmpty(run.Output))
        {
            html.Append("<pre class=\"small mb-0 sa-log-pre\">").Append(E(run.Output)).Append("</pre>");
        }

        html.Append("</details>");
    }

    internal static string Until(TimeSpan time)
    {
        static string Count(int n, string unit) => n == 1 ? $"in 1 {unit}" : $"in {n} {unit}s";

        var minutes = (int)Math.Round(time.TotalMinutes, MidpointRounding.AwayFromZero);
        return minutes < 1 ? "in less than a minute"
            : minutes < 60 ? Count(minutes, "minute")
            : minutes < 48 * 60 ? Count((minutes + 30) / 60, "hour")
            : Count((minutes + (12 * 60)) / (24 * 60), "day");
    }

    private static string E(string? text) => PanelResponse.Encode(text);
}

/// <summary><c>superadmin schedule</c>: the tasks, and a run of one of them.</summary>
internal sealed class ScheduleCommand(Scheduling scheduling, SchedulingRunner runner, TimeProvider time) : ISuperAdminCommand
{
    public string Name => "schedule";

    public string Usage => """
        schedule                        list the scheduled tasks with their next runs
        schedule run "<title>"          run a task now and wait for its end
        """;

    public async Task RunAsync(SuperAdminCommandContext context, CancellationToken ct)
    {
        var words = context.Arguments;
        if (words.Count == 0)
        {
            foreach (var task in scheduling.Tasks)
            {
                var next = task.Schedule.Next(time.GetUtcNow(), scheduling.TimeZone)?.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture) ?? "never";
                await context.Out.WriteLineAsync($"{task.Schedule.Expression,-16} {next,-24} {task.Title}");
            }

            if (scheduling.Tasks.Count == 0)
            {
                await context.Out.WriteLineAsync("superadmin: there are no scheduled tasks.");
            }

            return;
        }

        if (words is not ["run", var title])
        {
            throw new InvalidOperationException("Use: superadmin schedule, or superadmin schedule run \"<title>\".");
        }

        var found = scheduling.Tasks.FirstOrDefault(t => t.Title.Equals(title, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"There is no scheduled task \"{title}\". Run superadmin schedule to see them.");
        await context.Services.InitializeSuperAdminAsync(ct);
        var started = runner.Start(found, "a command", context.Out, ct) ?? throw new InvalidOperationException($"{found.Title} is running already.");
        var run = await started ?? throw new InvalidOperationException($"{found.Title} couldn't be run. The log tells why.");
        if (run.Failed)
        {
            throw new InvalidOperationException($"{found.Title} failed: {run.Error}");
        }

        await context.Out.WriteLineAsync($"superadmin: {found.Title} ended after {SchedulingRunner.Took(run.Milliseconds)}.");
    }
}
