using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SuperAdmin.Panel.Internal;

/// <summary>An entry of a log file: its first line, and the lines below it such as an exception.</summary>
internal sealed class LogEntry
{
    /// <summary>Where the entry starts in the file, in bytes.</summary>
    public long Offset { get; init; }

    public string? Time { get; set; }

    /// <summary>One of <see cref="LogReader.Levels"/>, or "" when the line has no level.</summary>
    public string Level { get; set; } = "";

    /// <summary>The logger's name, such as <c>Microsoft.EntityFrameworkCore.Database.Command</c>, when the line has one.</summary>
    public string? Category { get; set; }

    public string Message { get; set; } = "";

    /// <summary>The lines below the first, such as an exception with its stack trace.</summary>
    public StringBuilder Details { get; } = new();

    public string Badge => Level switch
    {
        "critical" or "error" => "text-bg-danger",
        "warning" => "text-bg-warning",
        "information" => "text-bg-info",
        "debug" => "text-bg-secondary",
        "trace" => "text-bg-light",
        _ => "text-bg-light",
    };

    /// <summary>The whole text, for search.</summary>
    public string Text => Details.Length == 0 ? (Category is null ? Message : Category + ": " + Message) : (Category is null ? Message : Category + ": " + Message) + "\n" + Details;
}

/// <summary>
/// Reads log files from their end. It knows the text of <c>AddSuperAdminFile</c> and Serilog (<c>2026-12-23 10:00:00.123 +00:00 [ERR] ...</c>),
/// Serilog's compact JSON (<c>{"@t":...}</c>), NLog (<c>date|ERROR|logger|message</c>), log4net (<c>date [thread] ERROR logger - message</c>)
/// and the console logger (<c>fail: Category[0]</c>).
/// </summary>
internal static partial class LogReader
{
    public const int PageSize = 50;

    private const int Chunk = 256 * 1024;

    /// <summary>How much of a file one search reads before it stops, so a search can't read gigabytes.</summary>
    private const long SearchLimit = 32L * 1024 * 1024;

    public static readonly string[] Levels = { "critical", "error", "warning", "information", "debug", "trace" };

    public sealed record Page(List<LogEntry> Entries, long Next, bool Partly);

    /// <summary>
    /// The entries before <paramref name="before"/> (the end of the file when negative), the latest first, that have the level and the
    /// words. <see cref="Page.Next"/> is where the next older page starts, or 0 at the start of the file.
    /// </summary>
    public static Page Read(string path, long before, string? level, string? search)
    {
        using var stream = Open(path);
        var end = before < 0 ? stream.Length : Math.Min(before, stream.Length);
        var found = new List<LogEntry>();
        var position = end;
        long read = 0;
        while (position > 0 && found.Count < PageSize)
        {
            if (read >= SearchLimit)
            {
                return new Page(found, position, true);
            }

            var (entries, start) = ReadBack(stream, position);
            read += position - start;
            for (var i = entries.Count - 1; i >= 0; i--)
            {
                if (Matches(entries[i], level, search))
                {
                    found.Add(entries[i]);
                    if (found.Count == PageSize)
                    {
                        // The next page starts with the entry after the last one shown.
                        return new Page(found, entries[i].Offset, false);
                    }
                }
            }

            position = start;
        }

        return new Page(found, 0, false);
    }

    /// <summary>The entries of the last <paramref name="limit"/> bytes of the file, in their order, and whether that is less than the file.</summary>
    public static (List<LogEntry> Entries, bool Partly) Tail(string path, long limit)
    {
        using var stream = Open(path);
        var start = Math.Max(0, stream.Length - limit);
        var entries = new List<LogEntry>();
        var position = stream.Length;
        while (position > start)
        {
            var (chunk, from) = ReadBack(stream, position);
            entries.InsertRange(0, chunk);
            position = from;
        }

        return (entries, start > 0);
    }

    public static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);

    /// <summary>
    /// The entries that end at <paramref name="end"/>, from a chunk before it that starts at the start of an entry, and that start.
    /// An entry longer than a chunk makes the chunk larger.
    /// </summary>
    private static (List<LogEntry> Entries, long Start) ReadBack(FileStream stream, long end)
    {
        var size = Chunk;
        while (true)
        {
            var start = Math.Max(0, end - size);
            var bytes = new byte[end - start];
            stream.Position = start;
            stream.ReadExactly(bytes);
            var lines = Lines(bytes, start);
            if (start > 0)
            {
                // The first line may be cut: entries start at the first header after it.
                var first = lines.FindIndex(1, l => Header(l.Text) is not null);
                if (first < 0)
                {
                    if (size >= 1024 * 1024)
                    {
                        return (Parse(lines.Skip(1).ToList()), lines.Count > 1 ? lines[1].Offset : end);
                    }

                    size *= 4;
                    continue;
                }

                lines = lines.GetRange(first, lines.Count - first);
            }

            return (Parse(lines), lines.Count > 0 ? lines[0].Offset : end);
        }
    }

    private static List<(long Offset, string Text)> Lines(byte[] bytes, long start)
    {
        var lines = new List<(long, string)>();
        var from = 0;
        for (var i = 0; i <= bytes.Length; i++)
        {
            if (i == bytes.Length || bytes[i] == (byte)'\n')
            {
                if (i > from || i < bytes.Length)
                {
                    var text = Encoding.UTF8.GetString(bytes, from, i - from).TrimEnd('\r').Replace("\0", "");
                    if (i < bytes.Length || text.Length > 0)
                    {
                        lines.Add((start + from, text));
                    }
                }

                from = i + 1;
            }
        }

        return lines;
    }

    private static List<LogEntry> Parse(List<(long Offset, string Text)> lines)
    {
        var entries = new List<LogEntry>();
        if (!lines.Any(l => Header(l.Text) is not null))
        {
            // A file of another form: each line is an entry.
            return lines.Where(l => l.Text.Length > 0).Select(l => new LogEntry { Offset = l.Offset, Message = l.Text }).ToList();
        }

        LogEntry? current = null;
        foreach (var (offset, text) in lines)
        {
            if (Header(text) is { } header)
            {
                current = new LogEntry { Offset = offset, Time = header.Time, Level = header.Level, Category = header.Category, Message = header.Message };
                if (header.Details is not null)
                {
                    current.Details.Append(header.Details);
                }

                entries.Add(current);
                continue;
            }

            if (current is null)
            {
                if (text.Length == 0)
                {
                    continue;
                }

                current = new LogEntry { Offset = offset, Message = text };
                entries.Add(current);
                continue;
            }

            if (current.Message.Length == 0 && current.Details.Length == 0)
            {
                // The console logger writes the message on the line below "fail: Category[0]".
                current.Message = text.Trim();
                continue;
            }

            if (current.Details.Length > 0)
            {
                current.Details.Append('\n');
            }

            current.Details.Append(text);
        }

        foreach (var entry in entries)
        {
            var details = entry.Details.ToString().TrimEnd();
            entry.Details.Clear().Append(details);
        }

        return entries;
    }

    private sealed record HeaderLine(string? Time, string Level, string? Category, string Message, string? Details);

    private static HeaderLine? Header(string line)
    {
        if (line.Length == 0)
        {
            return null;
        }

        if (line[0] == '{')
        {
            return Json(line);
        }

        if (SerilogLine().Match(line) is { Success: true } s)
        {
            var (category, message) = SplitCategory(s.Groups["message"].Value);
            return new HeaderLine(s.Groups["time"].Value, Level(s.Groups["level"].Value), category, message, null);
        }

        if (NLogLine().Match(line) is { Success: true } n && Level(n.Groups["level"].Value) is { Length: > 0 } nlevel)
        {
            return new HeaderLine(n.Groups["time"].Value, nlevel, Blank(n.Groups["logger"].Value), n.Groups["message"].Value, null);
        }

        if (Log4NetLine().Match(line) is { Success: true } l)
        {
            return new HeaderLine(l.Groups["time"].Value, Level(l.Groups["level"].Value), Blank(l.Groups["logger"].Value), l.Groups["message"].Value, null);
        }

        if (ConsoleLine().Match(line) is { Success: true } c)
        {
            return new HeaderLine(null, Level(c.Groups["level"].Value), c.Groups["category"].Value, c.Groups["message"].Value.Trim(), null);
        }

        return null;
    }

    private static HeaderLine? Json(string line)
    {
        try
        {
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("@t", out var time))
            {
                return null;
            }

            var level = root.TryGetProperty("@l", out var l) ? Level(l.GetString() ?? "") : "information";
            string message;
            if (root.TryGetProperty("@m", out var m))
            {
                message = m.GetString() ?? "";
            }
            else if (root.TryGetProperty("@mt", out var template))
            {
                message = TemplateHole().Replace(template.GetString() ?? "", hole =>
                    root.TryGetProperty(hole.Groups["name"].Value, out var value)
                        ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText()
                        : hole.Value);
            }
            else
            {
                message = "";
            }

            var category = root.TryGetProperty("SourceContext", out var source) ? source.GetString() : null;
            var details = root.TryGetProperty("@x", out var x) ? x.GetString() : null;
            return new HeaderLine(time.GetString()?.Replace('T', ' '), level.Length == 0 ? "information" : level, category, message, details);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static (string? Category, string Message) SplitCategory(string message)
    {
        var match = CategoryPrefix().Match(message);
        return match.Success ? (match.Groups["category"].Value, match.Groups["message"].Value) : (null, message);
    }

    private static string? Blank(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>The level of the words of the many loggers, as one of <see cref="Levels"/>, or "".</summary>
    public static string Level(string word) => word.Trim().ToLowerInvariant() switch
    {
        "ftl" or "fatal" or "crt" or "crit" or "critical" or "emergency" or "alert" => "critical",
        "err" or "eror" or "error" or "fail" => "error",
        "wrn" or "warn" or "warning" => "warning",
        "inf" or "info" or "information" or "notice" => "information",
        "dbg" or "dbug" or "debug" => "debug",
        "vrb" or "trc" or "trce" or "trace" or "verbose" => "trace",
        _ => "",
    };

    private static bool Matches(LogEntry entry, string? level, string? search) =>
        (string.IsNullOrEmpty(level) || entry.Level == level)
        && (string.IsNullOrEmpty(search) || entry.Text.Contains(search, StringComparison.OrdinalIgnoreCase));

    private const string Date = @"\d{4}-\d{2}-\d{2}[ T]\d{2}:\d{2}:\d{2}(?:[.,]\d+)?(?:\s?(?:[+-]\d{2}:?\d{2}|Z))?";

    [GeneratedRegex(@"^(?<time>" + Date + @")\s+\[(?<level>[A-Za-z]{3,11})\]\s?(?<message>.*)$")]
    private static partial Regex SerilogLine();

    [GeneratedRegex(@"^(?<time>" + Date + @")\|(?<level>[A-Za-z]+)\|(?<logger>[^|]*)\|(?<message>.*)$")]
    private static partial Regex NLogLine();

    [GeneratedRegex(@"^(?<time>" + Date + @")\s+(?:\[[^\]]*\]\s+)?(?<level>TRACE|DEBUG|INFO|WARN|WARNING|ERROR|FATAL|CRITICAL)\s+(?:(?<logger>[\w.`+<>]+)\s+-\s+)?(?<message>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Log4NetLine();

    [GeneratedRegex(@"^(?<level>trce|dbug|info|warn|fail|crit): (?<category>[^\s\[]+)(?:\[\d+\])?(?<message>.*)$")]
    private static partial Regex ConsoleLine();

    [GeneratedRegex(@"^(?<category>[A-Za-z_][\w`+]*(?:\.[A-Za-z_][\w`+]*)+(?:\[\d+\])?): (?<message>.*)$")]
    private static partial Regex CategoryPrefix();

    [GeneratedRegex(@"\{(?<name>[A-Za-z_][\w]*)(?:[,:][^}]*)?\}")]
    private static partial Regex TemplateHole();
}
