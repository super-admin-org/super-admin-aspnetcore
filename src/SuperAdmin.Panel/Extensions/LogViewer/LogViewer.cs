using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SuperAdmin.Panel.Internal;
using SuperAdmin.Rbac;

namespace SuperAdmin.Panel.Extensions;

/// <summary>Advice for a problem of the log: what it is, why it happens, and the steps that solve it.</summary>
public sealed class LogFix
{
    public required string Title { get; init; }

    public string Cause { get; init; } = "";

    public List<string> Steps { get; init; } = new();

    /// <summary>Commands or code that solve it, shown as code.</summary>
    public List<string> Commands { get; init; } = new();
}

/// <summary>
/// The log viewer: reads the log files of a folder, sums up their errors with the ways to solve them, and finds entries.
/// <code>
/// builder.Logging.AddSuperAdminFile();                       // writes logs/app-2026-12-23.log, if the app has no file log yet
/// builder.Services.AddSuperAdminExtension(new LogViewer());
/// </code>
/// It reads the files of <c>AddSuperAdminFile</c>, Serilog (text and compact JSON), NLog, log4net and the console logger.
/// </summary>
public sealed class LogViewer : IPanelExtension
{
    private readonly List<(Regex Pattern, LogFix Fix)> _suggestions = new();
    private bool _noSummary;

    /// <summary>The folder of the log files, relative to the content root or absolute. Default <c>logs</c>.</summary>
    public string Folder { get; init; } = "logs";

    /// <summary>The files that are logs. Default <c>*.log</c>, <c>*.txt</c>, <c>*.json</c> and <c>*.clef</c>.</summary>
    public IReadOnlyList<string> Patterns { get; init; } = new[] { "*.log", "*.txt", "*.json", "*.clef" };

    public string Name => "log-viewer";

    /// <summary>
    /// Adds advice of the application's own. The pattern is a regular expression, compared with the message, the logger and the
    /// exception without regard to case. These rules count before the ones of the log viewer, in the order they're added:
    /// <code>new LogViewer().Suggest("courier api", new LogFix { Title = "The courier doesn't answer", Steps = { "Look at their status page." } })</code>
    /// </summary>
    public LogViewer Suggest(string pattern, LogFix fix)
    {
        ArgumentNullException.ThrowIfNull(fix);
        _suggestions.Add((new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)), fix));
        return this;
    }

    /// <summary>Leaves the summary out, so the page shows only the entries.</summary>
    public LogViewer WithoutSummary()
    {
        _noSummary = true;
        return this;
    }

    public void Register(PanelExtensionBuilder panel)
    {
        var pages = new LogPages(this, _noSummary ? null : new LogAnalyzer(_suggestions));
        panel.Describe("Log viewer", "Reads the log files, sums up their errors, and suggests how to solve them.");
        panel.Menu("Log viewer", "icon-exclamation-triangle", "logs");
        panel.Permission("Logs", "ext.log-viewer", "logs", "logs/*");
        panel.Get("logs", pages.IndexAsync, "Log viewer");
        panel.Get("logs/{file}", pages.ShowAsync);
        panel.Get("logs/{file}/download", pages.DownloadAsync);
        panel.Post("logs/{file}/delete", pages.DeleteAsync);
        panel.Manual("logs", Manual);
        panel.Manual("logs/{file}", Manual);
    }

    private static readonly PageManual Manual = new()
    {
        Title = "Log viewer",
        English = "Read the application's log files, see a summary of their problems with the ways to solve them, and find entries.",
        Bangla = "অ্যাপ্লিকেশনের লগ ফাইল পড়ুন, সমস্যাগুলোর সারাংশ ও সমাধানের উপায় দেখুন, এবং এন্ট্রি খুঁজুন।",
        Steps =
        {
            new ManualStep("[data-manual='files']", "Choose a log file. The newest one opens first.", "একটি লগ ফাইল বেছে নিন। সবচেয়ে নতুনটি প্রথমে খোলে।"),
            new ManualStep("[data-manual='summary']", "Read the summary: the problems found, how often, and how to solve them.", "সারাংশ পড়ুন: কী সমস্যা পাওয়া গেছে, কতবার, এবং কীভাবে সমাধান করবেন।"),
            new ManualStep("[data-manual='search']", "Choose a level or type words to find entries.", "এন্ট্রি খুঁজতে লেভেল বেছে নিন বা শব্দ লিখুন।"),
            new ManualStep("[data-manual='download']", "Press Download to save the file, for example to send it to a developer.", "ফাইলটি সেভ করতে Download চাপুন, যেমন ডেভেলপারকে পাঠানোর জন্য।"),
            new ManualStep("[data-manual='delete']", "Delete an old file, or empty the newest one, which the application may still write to.", "পুরনো ফাইল মুছুন, বা সবচেয়ে নতুনটি খালি করুন, যেটিতে অ্যাপ্লিকেশন হয়তো এখনো লিখছে।"),
        },
        Docs = "log-viewer",
    };

    internal string FolderPath(IServiceProvider services) =>
        Path.GetFullPath(Path.Combine(services.GetRequiredService<IHostEnvironment>().ContentRootPath, Folder));
}

/// <summary>The pages of the log viewer.</summary>
internal sealed class LogPages(LogViewer viewer, LogAnalyzer? analyzer)
{
    private sealed record LogFile(string Name, string FullPath, long Size, DateTime Modified);

    private List<LogFile> Files(PanelContext context)
    {
        var folder = viewer.FolderPath(context.Services);
        if (!Directory.Exists(folder))
        {
            return new();
        }

        return viewer.Patterns
            .SelectMany(p => new DirectoryInfo(folder).EnumerateFiles(p, SearchOption.TopDirectoryOnly))
            .Where(f => (f.Attributes & FileAttributes.ReparsePoint) == 0)
            .DistinctBy(f => f.Name)
            .Select(f => new LogFile(f.Name, f.FullName, f.Length, f.LastWriteTime))
            .OrderByDescending(f => f.Modified)
            .ToList();
    }

    public async Task IndexAsync(PanelContext context)
    {
        var files = Files(context);
        if (files.Count == 0)
        {
            var folder = viewer.FolderPath(context.Services);
            await PanelResponse.ShowAsync(context, "Log viewer",
                "<div class=\"alert alert-info\" data-manual=\"files\">There are no log files in <code>" + E(folder) + "</code>. " +
                "Add <code>builder.Logging.AddSuperAdminFile();</code> to Program.cs to write them there, or point the log viewer to the folder of your log with <code>new LogViewer { Folder = \"...\" }</code>.</div>");
            return;
        }

        await OpenAsync(context, files, files[0]);
    }

    public async Task ShowAsync(PanelContext context)
    {
        var files = Files(context);
        if (Find(context, files) is not { } file)
        {
            await PanelResponse.NotFoundAsync(context, "There is no such log file.");
            return;
        }

        await OpenAsync(context, files, file);
    }

    public async Task DownloadAsync(PanelContext context)
    {
        if (Find(context, Files(context)) is not { } file)
        {
            await PanelResponse.NotFoundAsync(context, "There is no such log file.");
            return;
        }

        context.Http.Response.ContentType = "text/plain; charset=utf-8";
        context.Http.Response.Headers.ContentDisposition = "attachment; filename=\"" + file.Name.Replace("\"", "") + "\"";
        await using var stream = LogReader.Open(file.FullPath);
        await stream.CopyToAsync(context.Http.Response.Body, context.Cancelled);
    }

    public async Task DeleteAsync(PanelContext context)
    {
        var files = Files(context);
        if (Find(context, files) is not { } file)
        {
            await PanelResponse.NotFoundAsync(context, "There is no such log file.");
            return;
        }

        // The newest file is the one the application writes to: deleting it would lose the next entries, so it is emptied.
        var newest = file == files[0];
        try
        {
            if (newest)
            {
                await using var stream = new FileStream(file.FullPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                stream.SetLength(0);
            }
            else
            {
                File.Delete(file.FullPath);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PanelResponse.Redirect(context, "logs/" + Uri.EscapeDataString(file.Name), $"{file.Name} can't be changed: {error.Message}", isError: true);
            return;
        }

        PanelResponse.Redirect(context, newest ? "logs/" + Uri.EscapeDataString(file.Name) : "logs", (newest ? "Emptied " : "Deleted ") + file.Name + ".");
    }

    /// <summary>The file of the URL. The name is compared with the folder's list, so it can't lead out of the folder.</summary>
    private static LogFile? Find(PanelContext context, List<LogFile> files)
    {
        var name = context.Http.GetRouteValue("file") as string;
        return files.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));
    }

    private async Task OpenAsync(PanelContext context, List<LogFile> files, LogFile file)
    {
        var query = context.Http.Request.Query;
        var level = LogReader.Levels.Contains(query["level"].ToString()) ? query["level"].ToString() : "";
        var search = query["q"].ToString().Trim();
        long before = -1;
        if (query.ContainsKey("before") && (!long.TryParse(query["before"], NumberStyles.None, CultureInfo.InvariantCulture, out before) || before < 0))
        {
            await PanelResponse.NotFoundAsync(context);
            return;
        }

        LogReader.Page page;
        LogAnalyzer.Summary? summary = null;
        try
        {
            page = LogReader.Read(file.FullPath, before, level, search);
            if (analyzer is not null && before < 0)
            {
                summary = analyzer.Summarize(file.FullPath);
                if (summary.Total == 0)
                {
                    summary = null;
                }
            }
        }
        catch (FileNotFoundException)
        {
            await PanelResponse.NotFoundAsync(context, "The log file is gone.");
            return;
        }

        var address = context.Url("logs/" + Uri.EscapeDataString(file.Name));
        string Link(long older, string? withLevel = null)
        {
            var parts = new List<string>();
            var l = withLevel ?? level;
            if (l.Length > 0)
            {
                parts.Add("level=" + l);
            }

            if (search.Length > 0)
            {
                parts.Add("q=" + Uri.EscapeDataString(search));
            }

            if (older > 0)
            {
                parts.Add("before=" + older.ToString(CultureInfo.InvariantCulture));
            }

            return parts.Count == 0 ? address : address + "?" + string.Join('&', parts);
        }

        var canDelete = await context.CanAsync("logs/" + file.Name + "/delete", "POST");
        var html = new StringBuilder("<div class=\"row g-3\"><div class=\"col-12 col-lg-3\">");
        html.Append("<div class=\"card\" data-manual=\"files\"><div class=\"card-header\">Files <span class=\"text-body-secondary\">(").Append(files.Count).Append(")</span></div><div class=\"list-group list-group-flush\">");
        foreach (var f in files)
        {
            html.Append("<a class=\"list-group-item list-group-item-action").Append(f == file ? " active\" aria-current=\"page" : "").Append("\" href=\"")
                .Append(E(context.Url("logs/" + Uri.EscapeDataString(f.Name)))).Append("\"><div class=\"text-break\">").Append(E(f.Name))
                .Append("</div><small class=\"").Append(f == file ? "" : "text-body-secondary").Append("\">").Append(Size(f.Size)).Append(" · ")
                .Append(f.Modified.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append("</small></a>");
        }

        html.Append("</div></div></div><div class=\"col-12 col-lg-9\">");
        if (summary is not null)
        {
            Summary(html, summary, address, level);
        }

        html.Append("<div class=\"card\" id=\"entries\"><div class=\"card-header d-flex flex-wrap gap-2 align-items-center\">")
            .Append("<form method=\"get\" action=\"").Append(E(address)).Append("#entries\" class=\"d-flex flex-wrap gap-2 me-auto\" data-manual=\"search\" role=\"search\">")
            .Append("<select name=\"level\" class=\"form-select form-select-sm w-auto\" aria-label=\"Level\"><option value=\"\">All levels</option>");
        foreach (var l in LogReader.Levels)
        {
            html.Append("<option value=\"").Append(l).Append('"').Append(l == level ? " selected" : "").Append('>').Append(Word(l)).Append("</option>");
        }

        html.Append("</select><input type=\"search\" name=\"q\" class=\"form-control form-control-sm w-auto\" placeholder=\"Find words\" aria-label=\"Find words\" value=\"")
            .Append(E(search)).Append("\" /><button type=\"submit\" class=\"btn btn-sm btn-outline-secondary\"><i class=\"icon-search\"></i> Find</button></form>")
            .Append("<a class=\"btn btn-sm btn-outline-secondary\" href=\"").Append(E(address + "/download")).Append("\" data-manual=\"download\"><i class=\"icon-download\"></i> Download</a>");
        if (canDelete)
        {
            var newest = file == files[0];
            html.Append("<form method=\"post\" action=\"").Append(E(address + "/delete")).Append("\" data-confirm=\"")
                .Append(E(newest ? $"Empty {file.Name}? Its entries are lost." : $"Delete {file.Name}?")).Append("\" data-manual=\"delete\">")
                .Append(context.AntiforgeryField())
                .Append("<button type=\"submit\" class=\"btn btn-sm btn-outline-danger\"><i class=\"icon-trash\"></i> ").Append(newest ? "Empty" : "Delete").Append("</button></form>");
        }

        html.Append("</div>");
        if (page.Entries.Count == 0)
        {
            html.Append("<div class=\"card-body text-body-secondary\">").Append(level.Length > 0 || search.Length > 0 ? "No entries match." : "The file has no entries.").Append("</div>");
        }
        else
        {
            html.Append("<ul class=\"list-group list-group-flush sa-log-entries\">");
            foreach (var entry in page.Entries)
            {
                Entry(html, entry);
            }

            html.Append("</ul>");
        }

        html.Append("<div class=\"card-footer d-flex flex-wrap gap-2 align-items-center\">");
        if (before >= 0)
        {
            html.Append("<a class=\"btn btn-sm btn-outline-secondary\" href=\"").Append(E(Link(0))).Append("#entries\"><i class=\"icon-angle-double-up\"></i> Latest</a>");
        }

        if (page.Next > 0)
        {
            html.Append("<a class=\"btn btn-sm btn-outline-secondary\" href=\"").Append(E(Link(page.Next))).Append("#entries\">Older <i class=\"icon-angle-down\"></i></a>");
        }

        if (page.Partly)
        {
            html.Append("<span class=\"small text-body-secondary\">The search read 32 MB and stopped. Older shows more.</span>");
        }

        html.Append("</div></div></div></div>");
        await PanelResponse.ShowAsync(context, "Log viewer", html.ToString(), file.Name);
    }

    private static void Summary(StringBuilder html, LogAnalyzer.Summary s, string address, string level)
    {
        html.Append("<section class=\"card mb-3\" data-manual=\"summary\" aria-labelledby=\"log-summary\"><div class=\"card-header d-flex flex-wrap justify-content-between gap-2\">")
            .Append("<span id=\"log-summary\">Summary</span><small class=\"text-body-secondary\">")
            .Append(s.Partly ? $"last {Size(s.Scanned)} of {Size(s.Size)}" : $"whole file, {Size(s.Size)}");
        if (s.First is not null)
        {
            html.Append(" · ").Append(E(s.First)).Append(" – ").Append(E(s.Last));
        }

        html.Append("</small></div><div class=\"card-body\"><nav class=\"d-flex flex-wrap gap-2 mb-3\" aria-label=\"Entries by level\">")
            .Append("<a class=\"badge text-bg-secondary text-decoration-none").Append(level.Length == 0 ? " border border-2 border-primary" : "").Append("\" href=\"").Append(E(address)).Append("#entries\">All ").Append(s.Total).Append("</a>");
        foreach (var l in LogReader.Levels.Where(s.Counts.ContainsKey))
        {
            html.Append("<a class=\"badge ").Append(new LogEntry { Level = l }.Badge).Append(" text-decoration-none").Append(level == l ? " border border-2 border-primary" : "").Append("\" href=\"")
                .Append(E(address + "?level=" + l)).Append("#entries\">").Append(Word(l)).Append(' ').Append(s.Counts[l]).Append("</a>");
        }

        html.Append("</nav>");
        if (s.Issues.Count == 0)
        {
            html.Append("<p class=\"mb-0\">No errors or warnings. Nothing needs to be done.</p>");
        }
        else
        {
            html.Append("<p>").Append(s.Alerts).Append(s.Alerts == 1 ? " error or warning" : " errors and warnings").Append(" in ").Append(s.IssueCount)
                .Append(s.IssueCount == 1 ? " issue" : " different issues").Append(s.Issues.Count < s.IssueCount ? $", the first {s.Issues.Count} shown" : "").Append(".</p>");
            foreach (var g in s.Issues)
            {
                html.Append("<article class=\"border-start border-4 ").Append(g.Latest.Level == "warning" ? "border-warning" : "border-danger").Append(" ps-3 py-2 mb-3\">")
                    .Append("<div class=\"d-flex flex-wrap align-items-center gap-2 mb-1\"><span class=\"badge ").Append(g.Latest.Badge).Append("\">").Append(Word(g.Latest.Level))
                    .Append("</span><span class=\"badge text-bg-secondary\">").Append(g.Count).Append("×</span><h3 class=\"h6 mb-0\">").Append(E(g.Fix.Title)).Append("</h3>")
                    .Append(g.Known ? "" : "<small class=\"text-body-secondary\">general advice</small>").Append("</div>")
                    .Append("<p class=\"mb-1 text-break\">").Append(E(Clip(g.Latest.Message, 400))).Append("</p>");
                if (g.ExceptionType is not null)
                {
                    html.Append("<p class=\"small text-body-secondary mb-1 text-break\"><code>").Append(E(g.ExceptionType)).Append("</code>")
                        .Append(g.ExceptionMessage is null ? "" : ": " + E(Clip(g.ExceptionMessage, 300))).Append("</p>");
                }

                if (g.Sql is not null)
                {
                    html.Append("<pre class=\"small bg-body-tertiary p-2 rounded mb-1 sa-log-pre\">").Append(E(g.Sql)).Append("</pre>");
                }

                html.Append("<p class=\"small text-body-secondary d-flex flex-wrap gap-3 mb-2\">");
                if (g.Location is not null)
                {
                    html.Append("<span class=\"font-monospace text-break\">").Append(E(g.Location)).Append("</span>");
                }

                if (g.Latest.Category is not null)
                {
                    html.Append("<span class=\"font-monospace text-break\">").Append(E(g.Latest.Category)).Append("</span>");
                }

                if (g.Latest.Time is not null)
                {
                    html.Append("<span>").Append(g.Count > 1 && g.FirstTime is not null ? "first " + E(g.FirstTime) + ", last " : "").Append(E(g.Latest.Time)).Append("</span>");
                }

                html.Append("</p><details class=\"mb-1\"><summary class=\"btn btn-sm btn-primary\">How to fix</summary><div class=\"mt-2\">");
                if (g.Fix.Cause.Length > 0)
                {
                    html.Append("<p>").Append(E(g.Fix.Cause)).Append("</p>");
                }

                if (g.Fix.Steps.Count > 0)
                {
                    html.Append("<ol>");
                    foreach (var step in g.Fix.Steps)
                    {
                        html.Append("<li>").Append(E(step)).Append("</li>");
                    }

                    html.Append("</ol>");
                }

                if (g.Fix.Commands.Count > 0)
                {
                    html.Append("<pre class=\"small bg-dark text-light p-2 rounded\">").Append(E(string.Join('\n', g.Fix.Commands))).Append("</pre>");
                }

                html.Append("<p class=\"small text-body-secondary mb-0\">The advice is chosen by the words of the message. Compare it with the full trace before you act.</p></div></details>");
                if (g.Latest.Details.Length > 0)
                {
                    html.Append("<details><summary class=\"btn btn-sm btn-outline-secondary\">Full trace</summary><pre class=\"small mt-2 sa-log-pre\">")
                        .Append(E(g.Latest.Details.ToString())).Append("</pre></details>");
                }

                html.Append("</article>");
            }
        }

        if (s.Activity.Count > 0)
        {
            html.Append("<details><summary>Information and debug: ").Append(s.ActivityCount).Append(s.ActivityCount == 1 ? " message" : " different messages")
                .Append(s.Activity.Count < s.ActivityCount ? $", the {s.Activity.Count} most frequent shown" : "").Append("</summary><ul class=\"list-unstyled mt-2 mb-0\">");
            foreach (var g in s.Activity)
            {
                html.Append("<li class=\"d-flex gap-2 py-1 border-bottom small\"><span class=\"badge ").Append(g.Latest.Badge).Append("\">").Append(Word(g.Latest.Level))
                    .Append("</span><span class=\"text-body-secondary\">").Append(g.Count).Append("×</span><span class=\"text-truncate\">").Append(E(Clip(g.Latest.Message, 200))).Append("</span></li>");
            }

            html.Append("</ul></details>");
        }

        html.Append("</div></section>");
    }

    private static void Entry(StringBuilder html, LogEntry entry)
    {
        html.Append("<li class=\"list-group-item\"><div class=\"d-flex flex-wrap gap-2 align-items-baseline\">");
        if (entry.Level.Length > 0)
        {
            html.Append("<span class=\"badge ").Append(entry.Badge).Append("\">").Append(Word(entry.Level)).Append("</span>");
        }

        if (entry.Time is not null)
        {
            html.Append("<time class=\"small text-body-secondary font-monospace\">").Append(E(entry.Time)).Append("</time>");
        }

        if (entry.Category is not null)
        {
            html.Append("<span class=\"small text-body-secondary font-monospace text-break\">").Append(E(entry.Category)).Append("</span>");
        }

        html.Append("</div><div class=\"text-break\">").Append(E(Clip(entry.Message, 2000))).Append("</div>");
        if (entry.Details.Length > 0)
        {
            html.Append("<details><summary class=\"small\">More</summary><pre class=\"small mb-0 sa-log-pre\">").Append(E(Clip(entry.Details.ToString(), 20000))).Append("</pre></details>");
        }

        html.Append("</li>");
    }

    private static string Word(string level) => level.Length == 0 ? "" : char.ToUpperInvariant(level[0]) + level[1..];

    private static string Clip(string text, int length) => text.Length <= length ? text : text[..length] + " …";

    internal static string Size(long bytes) => bytes switch
    {
        < 1024 => bytes + " B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB",
        < 1024L * 1024 * 1024 => (bytes / 1024.0 / 1024).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
        _ => (bytes / 1024.0 / 1024 / 1024).ToString("0.0", CultureInfo.InvariantCulture) + " GB",
    };

    private static string E(string? text) => ValueText.Encode(text);
}
