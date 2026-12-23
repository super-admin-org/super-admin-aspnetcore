using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Domain;

namespace SuperAdmin.Rbac.Management;

/// <summary>Writes operation log entries as a CSV file, one row at a time.</summary>
internal sealed class LogCsvResult : IActionResult
{
    private const int FlushEvery = 200;

    private static readonly string[] Header =
    {
        "Id", "Time (UTC)", "User", "Method", "Path", "Query", "Status", "Duration (ms)", "IP", "User agent", "Input",
    };

    private readonly IAsyncEnumerable<SaOperationLog> _entries;

    public LogCsvResult(IAsyncEnumerable<SaOperationLog> entries) => _entries = entries;

    public async Task ExecuteResultAsync(ActionContext context)
    {
        var response = context.HttpContext.Response;
        response.ContentType = "text/csv; charset=utf-8";
        response.Headers.ContentDisposition = "attachment; filename=\"operation-log.csv\"";
        response.Headers.CacheControl = "no-store";

        // The byte order mark tells Excel that the file is UTF-8.
        await using var writer = new StreamWriter(response.Body, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        await writer.WriteLineAsync(Line(Header));
        var rows = 0;
        await foreach (var l in _entries)
        {
            await writer.WriteLineAsync(Line(
                l.Id.ToString(CultureInfo.InvariantCulture),
                l.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                l.UserName,
                l.Method,
                l.Path,
                l.QueryString,
                l.StatusCode.ToString(CultureInfo.InvariantCulture),
                l.DurationMs.ToString(CultureInfo.InvariantCulture),
                l.Ip,
                l.UserAgent,
                l.Input));
            if (++rows % FlushEvery == 0)
            {
                await writer.FlushAsync(context.HttpContext.RequestAborted);
            }
        }
    }

    private static string Line(params string?[] values) => string.Join(',', values.Select(Cell));

    /// <summary>
    /// A log holds text that anyone may send, such as the user agent. A spreadsheet would run a cell that starts with
    /// one of these characters as a formula, so an apostrophe makes it text.
    /// </summary>
    internal static string Cell(string? value)
    {
        value ??= "";
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }

        return value.AsSpan().IndexOfAny("\",\r\n") >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }
}
