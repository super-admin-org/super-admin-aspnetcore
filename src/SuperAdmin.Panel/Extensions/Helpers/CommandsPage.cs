using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using SuperAdmin.Panel.Internal;

namespace SuperAdmin.Panel.Extensions;

/// <summary>Runs the <c>superadmin</c> commands inside the application and shows what they print.</summary>
internal sealed partial class CommandsPage(Helpers helpers)
{
    private const int OutputLimit = 100_000;

    private sealed record Result(int Code, string Output, string? Error, TimeSpan Took);

    /// <summary>A command's first line in the usage text: two spaces and its name.</summary>
    [GeneratedRegex("^  (?<name>[a-z][a-z0-9-]*)(?=\\s|$)", RegexOptions.Multiline)]
    private static partial Regex CommandLine();

    public Task ShowAsync(PanelContext context) => ShowAsync(context, context.Http.Request.Query["command"].ToString(), null);

    public async Task RunAsync(PanelContext context)
    {
        var form = await context.Http.Request.ReadFormAsync(context.Cancelled);
        var line = form["command"].ToString().Trim();
        await ShowAsync(context, line, await RunAsync(context, line));
    }

    private async Task<Result> RunAsync(PanelContext context, string line)
    {
        if (Split(line) is not { } words)
        {
            return new Result(1, "", "A quote isn't closed.", TimeSpan.Zero);
        }

        if (words.Count > 0 && words[0].Equals("superadmin", StringComparison.OrdinalIgnoreCase))
        {
            words.RemoveAt(0);
        }

        if (words.Count == 0)
        {
            return new Result(1, "", "Type a command, such as menu --dry-run.", TimeSpan.Zero);
        }

        var output = new TailWriter(OutputLimit, null);
        var clock = Stopwatch.StartNew();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(context.Cancelled);
        limit.CancelAfter(helpers.CommandTimeout);
        try
        {
            var code = await context.Services
                .RunSuperAdminCommandAsync(words, output, output, context.Services.GetServices<EndpointDataSource>(), limit.Token);
            return new Result(code, output.ToString(), null, clock.Elapsed);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            return new Result(1, output.ToString(), $"The command was stopped after {helpers.CommandTimeout.TotalSeconds:0} seconds.", clock.Elapsed);
        }
        catch (Exception error)
        {
            return new Result(1, output.ToString(), error.Message, clock.Elapsed);
        }
    }

    /// <summary>The words of a line, as a shell splits it: <c>'a b'</c> and <c>"a b"</c> are one word. Null when a quote isn't closed.</summary>
    internal static List<string>? Split(string line)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        var quote = '\0';
        var started = false;
        foreach (var c in line)
        {
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                else
                {
                    word.Append(c);
                }
            }
            else if (c is '"' or '\'')
            {
                (quote, started) = (c, true);
            }
            else if (char.IsWhiteSpace(c))
            {
                if (started)
                {
                    words.Add(word.ToString());
                    word.Clear();
                    started = false;
                }
            }
            else
            {
                word.Append(c);
                started = true;
            }
        }

        if (started)
        {
            words.Add(word.ToString());
        }

        return quote == '\0' ? words : null;
    }

    private async Task ShowAsync(PanelContext context, string line, Result? result)
    {
        var usage = new StringWriter();
        await context.Services.RunSuperAdminCommandAsync(Array.Empty<string>(), usage, usage, null, context.Cancelled);
        var address = context.Url("helpers/commands");

        var html = new StringBuilder("<div class=\"card mb-3\"><form method=\"post\" class=\"card-body\" action=\"").Append(E(address)).Append("\">")
            .Append(context.AntiforgeryField())
            .Append("<label class=\"form-label\" for=\"command\">Command</label><div class=\"input-group\"><span class=\"input-group-text font-monospace\">superadmin</span>")
            .Append("<input class=\"form-control font-monospace\" id=\"command\" name=\"command\" autocomplete=\"off\" spellcheck=\"false\" required placeholder=\"menu --dry-run\" value=\"").Append(E(line))
            .Append("\" /><button type=\"submit\" class=\"btn btn-primary\" data-manual=\"run\"><i class=\"icon-play\"></i> Run</button></div>")
            .Append("<div class=\"form-text\">The command runs in this application, and can't ask for input.</div></form></div>");
        if (result is not null)
        {
            html.Append("<div class=\"card mb-3\" data-manual=\"result\"><div class=\"card-header d-flex flex-wrap gap-2 align-items-center\">")
                .Append(result.Code == 0 ? "<span class=\"badge text-bg-success\">OK</span>" : $"<span class=\"badge text-bg-danger\">Exit code {result.Code}</span>")
                .Append("<small class=\"text-body-secondary\">").Append(SchedulingRunner.Took((long)result.Took.TotalMilliseconds)).Append("</small></div><div class=\"card-body\">");
            if (result.Error is not null)
            {
                html.Append("<p class=\"text-danger text-break\">").Append(E(result.Error)).Append("</p>");
            }

            html.Append("<pre class=\"small mb-0 sa-log-pre\">").Append(result.Output.Length == 0 ? "(no output)" : E(result.Output)).Append("</pre></div></div>");
        }

        // Each name links to this page with the command in the box.
        var text = E(usage.ToString().ReplaceLineEndings("\n").Trim('\n'));
        var list = CommandLine().Replace(text, m => $"  <a href=\"{E(address)}?command={m.Groups["name"].Value}\">{m.Groups["name"].Value}</a>");
        html.Append("<div class=\"card\"><div class=\"card-header\">Commands</div><div class=\"card-body\"><pre class=\"small mb-0\" data-manual=\"commands\">").Append(list).Append("</pre></div></div>");
        await PanelResponse.ShowAsync(context, "Commands", html.ToString());
    }

    private static string E(string? text) => PanelResponse.Encode(text);
}
