using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace SuperAdmin.Panel.Extensions;

/// <summary>The database terminal: runs SQL on the connection of a DbContext.</summary>
internal sealed class DatabasePage(Helpers helpers)
{
    private const int CellLimit = 2000;

    private sealed class Result
    {
        public List<string> Columns { get; } = new();

        public List<string?[]> Rows { get; } = new();

        public bool More { get; set; }

        public int Changed { get; set; } = -1;

        public string? Error { get; set; }

        public TimeSpan Took { get; set; }

        public bool Vertical { get; set; }
    }

    public Task ShowAsync(PanelContext context) => ShowAsync(context, null, "", null);

    public async Task RunAsync(PanelContext context)
    {
        var form = await context.Http.Request.ReadFormAsync(context.Cancelled);
        var sql = form["sql"].ToString().Trim();
        var type = helpers.Contexts().FirstOrDefault(t => t.FullName == form["context"].ToString());
        if (type is null)
        {
            await ShowAsync(context, null, sql, new Result { Error = "Choose a database." });
            return;
        }

        await ShowAsync(context, type, sql, sql.Length == 0 ? new Result { Error = "Type a statement, such as select 1." } : await QueryAsync(context, type, sql));
    }

    private async Task<Result> QueryAsync(PanelContext context, Type type, string sql)
    {
        var result = new Result();

        // As in the MySQL client: \G shows each row as a list of its columns.
        if (sql.EndsWith("\\G", StringComparison.Ordinal))
        {
            result.Vertical = true;
            sql = sql[..^2];
        }

        var clock = Stopwatch.StartNew();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(context.Cancelled);
        limit.CancelAfter(helpers.QueryTimeout);
        try
        {
            await using var scope = context.Get<IServiceScopeFactory>().CreateAsyncScope();
            await using var db = Helpers.Open(scope.ServiceProvider, type);
            if (!db.Database.IsRelational())
            {
                result.Error = $"{type.Name} has no SQL database.";
                return result;
            }

            await db.Database.OpenConnectionAsync(limit.Token);
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = sql.Trim();
            command.CommandTimeout = (int)Math.Max(1, helpers.QueryTimeout.TotalSeconds);
            await using var reader = await command.ExecuteReaderAsync(limit.Token);
            do
            {
                // The first rows show; the statements after them still run.
                if (result.Columns.Count > 0 || reader.FieldCount == 0)
                {
                    continue;
                }

                for (var i = 0; i < reader.FieldCount; i++)
                {
                    result.Columns.Add(reader.GetName(i));
                }

                while (await reader.ReadAsync(limit.Token))
                {
                    if (result.Rows.Count == helpers.RowLimit)
                    {
                        result.More = true;
                        break;
                    }

                    var row = new string?[reader.FieldCount];
                    for (var i = 0; i < row.Length; i++)
                    {
                        row[i] = Cell(reader, i);
                    }

                    result.Rows.Add(row);
                }
            }
            while (await reader.NextResultAsync(limit.Token));
            await reader.CloseAsync();
            result.Changed = reader.RecordsAffected;
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            result.Error = $"The query was stopped after {helpers.QueryTimeout.TotalSeconds:0} seconds.";
        }
        catch (Exception error) when (error is DbException or InvalidOperationException or NotSupportedException or ArgumentException or FormatException or OverflowException)
        {
            result.Error = error.Message;
        }
        finally
        {
            result.Took = clock.Elapsed;
        }

        return result;
    }

    private static string? Cell(DbDataReader reader, int i)
    {
        if (reader.IsDBNull(i))
        {
            return null;
        }

        var text = reader.GetValue(i) switch
        {
            byte[] bytes => "0x" + Convert.ToHexString(bytes, 0, Math.Min(bytes.Length, 64)) + (bytes.Length > 64 ? $"… ({bytes.Length} bytes)" : ""),
            DateTime time => time.ToString(time.Millisecond == 0 ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
            DateTimeOffset time => time.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
            string value => value,
            Array list => "{" + string.Join(", ", list.Cast<object?>().Select(v => Convert.ToString(v, CultureInfo.InvariantCulture))) + "}",
            var value => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
        };
        return text.Length > CellLimit ? text[..CellLimit] + "…" : text;
    }

    private async Task ShowAsync(PanelContext context, Type? chosen, string sql, Result? result)
    {
        var types = helpers.Contexts();
        var html = new StringBuilder("<div class=\"card mb-3\"><form method=\"post\" class=\"card-body\" action=\"")
            .Append(E(context.Url("helpers/database"))).Append("\">").Append(context.AntiforgeryField())
            .Append("<div class=\"mb-3\"><label class=\"form-label\" for=\"database-context\">Database</label><select class=\"form-select\" id=\"database-context\" name=\"context\">");
        foreach (var type in types)
        {
            html.Append("<option value=\"").Append(E(type.FullName)).Append('"').Append(type == chosen ? " selected" : "").Append('>').Append(E(type.Name)).Append("</option>");
        }

        html.Append("</select></div><div class=\"mb-3\"><label class=\"form-label\" for=\"database-sql\">SQL</label><textarea class=\"form-control font-monospace\" id=\"database-sql\" name=\"sql\" rows=\"5\" spellcheck=\"false\" required>")
            .Append('\n').Append(E(sql)).Append("</textarea><div class=\"form-text\">It runs at once, and a change can't be undone. End a query with <code>\\G</code> to show each row as a list.</div></div>")
            .Append("<button type=\"submit\" class=\"btn btn-primary\" data-manual=\"run\"><i class=\"icon-play\"></i> Run</button></form></div>");
        if (result is not null)
        {
            Show(html, result);
        }

        await PanelResponse.ShowAsync(context, "Database terminal", html.ToString());
    }

    private static void Show(StringBuilder html, Result r)
    {
        var took = FormattableString.Invariant($"{r.Took.TotalSeconds:0.00} s");
        if (r.Error is not null)
        {
            html.Append("<div class=\"alert alert-danger text-break\" role=\"alert\" data-manual=\"result\">").Append(E(r.Error)).Append("</div>");
            return;
        }

        if (r.Columns.Count == 0)
        {
            html.Append("<div class=\"alert alert-success\" role=\"status\" data-manual=\"result\">")
                .Append(r.Changed < 0 ? "Done" : r.Changed == 1 ? "1 row changed" : $"{r.Changed} rows changed").Append(" in ").Append(took).Append(".</div>");
            return;
        }

        html.Append("<div class=\"card\" data-manual=\"result\"><div class=\"card-header\">")
            .Append(r.More ? $"The first {r.Rows.Count} rows" : r.Rows.Count == 1 ? "1 row" : $"{r.Rows.Count} rows").Append(" <span class=\"text-body-secondary\">in ").Append(took).Append("</span></div>");
        if (r.Vertical)
        {
            html.Append("<div class=\"card-body\">");
            for (var i = 0; i < r.Rows.Count; i++)
            {
                html.Append("<h3 class=\"h6\">Row ").Append(i + 1).Append("</h3><dl class=\"row small\">");
                for (var c = 0; c < r.Columns.Count; c++)
                {
                    html.Append("<dt class=\"col-sm-3 text-break\">").Append(E(r.Columns[c])).Append("</dt><dd class=\"col-sm-9 font-monospace text-break mb-1\">").Append(Value(r.Rows[i][c])).Append("</dd>");
                }

                html.Append("</dl>");
            }

            html.Append("</div></div>");
            return;
        }

        html.Append("<div class=\"table-responsive sa-table-wrap sa-sql-result\"><table class=\"table table-sm small mb-0\"><thead><tr>");
        foreach (var column in r.Columns)
        {
            html.Append("<th scope=\"col\" class=\"text-nowrap\">").Append(E(column)).Append("</th>");
        }

        html.Append("</tr></thead><tbody>");
        foreach (var row in r.Rows)
        {
            html.Append("<tr>");
            foreach (var cell in row)
            {
                html.Append("<td class=\"font-monospace\">").Append(Value(cell)).Append("</td>");
            }

            html.Append("</tr>");
        }

        html.Append("</tbody></table></div></div>");
    }

    private static string Value(string? text) => text is null ? "<span class=\"text-body-secondary fst-italic\">NULL</span>" : E(text);

    private static string E(string? text) => PanelResponse.Encode(text);
}
