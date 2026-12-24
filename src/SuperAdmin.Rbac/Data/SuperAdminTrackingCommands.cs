using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Hierarchy;
using SuperAdmin.Rbac.History;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.Data;

/// <summary>The commands of the user hierarchy, the change history, the manuals and the secrets of the operation log.</summary>
internal static partial class SuperAdminCommands
{
    [GeneratedRegex("passw|secret|token|recovery_code", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretText();

    private static async Task HierarchyAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        if (Flag(args, "--enable") && Flag(args, "--disable"))
        {
            throw new InvalidOperationException("Use --enable or --disable, not both.");
        }

        var input = new HierarchyInput
        {
            Enabled = Flag(args, "--enable") ? true : Flag(args, "--disable") ? false : null,
            InheritPermissions = OnOrOff(args, "--permissions"),
            InheritRows = OnOrOff(args, "--rows"),
            LimitUsers = OnOrOff(args, "--users"),
        };
        await SuperAdminInitializer.InitializeAsync(services, ct);
        var settings = services.GetRequiredService<IPanelSettings>();
        if ((input.Enabled ?? input.InheritPermissions ?? input.InheritRows ?? input.LimitUsers) is not null)
        {
            await settings.SaveHierarchyAsync(AccessSnapshot.System, input, ct);
            Out.WriteLine("superadmin: hierarchy settings saved.");
        }

        var now = (await settings.GetAsync(ct)).Hierarchy;
        await using var db = await services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync(ct);
        var tree = await UserTree.LoadAsync(db, ct);
        var top = tree.Root(now.TopUserId) is int root ? await db.Users.Where(u => u.Id == root).Select(u => u.UserName).FirstOrDefaultAsync(ct) : null;
        Row("User hierarchy", Word(now.Enabled));
        Row("Inherit permissions", Word(now.InheritPermissions));
        Row("Inherit list rows", Word(now.InheritRows));
        Row("Limit users page", Word(now.LimitUsers));
        Row("Top user", top ?? "none");
        Row("Users", tree.Ids.Count.ToString(CultureInfo.InvariantCulture));

        static string Word(bool value) => value ? "on" : "off";
    }

    private static async Task HistoryAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        int? days = null;
        if (Flag(args, "--prune") || Option(args, "--prune") is not null)
        {
            days = int.TryParse(Option(args, "--prune"), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
                ? number
                : throw new InvalidOperationException("Say how many days to keep: superadmin history --prune <days>");
        }

        await SuperAdminInitializer.InitializeAsync(services, ct);
        await using var scope = services.CreateAsyncScope();
        var history = scope.ServiceProvider.GetRequiredService<ChangeHistoryService>();
        if (days is int keep)
        {
            if (!Flag(args, "--force") && !Confirm($"Delete the history older than {keep} days? Those changes can't be rolled back any more."))
            {
                Out.WriteLine("superadmin: nothing was deleted.");
                return;
            }

            Out.WriteLine($"superadmin: {await history.PruneAsync(keep, ct)} history entries deleted.");
            return;
        }

        var stats = await history.GetStatsAsync(ct);
        Row("Recording", stats.IsRecording ? "on" : "off");
        Row("Entries", stats.Entries.ToString(CultureInfo.InvariantCulture));
        Row("Oldest", stats.Oldest?.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture) ?? "none");
    }

    private static async Task ManualAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        var all = args.ElementAtOrDefault(2)?.ToLowerInvariant() is { } word && !word.StartsWith("--", StringComparison.Ordinal) ? ShowOrHide(word, "manual") : null;
        var own = ShowOrHide(Option(args, "--super-admin"), "--super-admin");
        var project = ShowOrHide(Option(args, "--project"), "--project");
        ManualLanguage? language = Option(args, "--language") is not { } text
            ? null
            : Enum.GetNames<ManualLanguage>().Contains(text, StringComparer.OrdinalIgnoreCase)
                ? Enum.Parse<ManualLanguage>(text, ignoreCase: true)
                : throw new InvalidOperationException("--language is english, bangla or both.");

        await SuperAdminInitializer.InitializeAsync(services, ct);
        var settings = services.GetRequiredService<IPanelSettings>();
        if ((all ?? own ?? project) is not null || language is not null)
        {
            var stored = await settings.GetStoredAsync(ct);
            stored.ShowManual = all ?? stored.ShowManual;
            stored.ShowPanelManuals = own ?? stored.ShowPanelManuals;
            stored.ShowProjectManuals = project ?? stored.ShowProjectManuals;
            stored.ManualLanguage = language ?? stored.ManualLanguage;
            await settings.SaveAsync(AccessSnapshot.System, stored, ct);
            Out.WriteLine("superadmin: manual settings saved.");
        }

        var now = await settings.GetAsync(ct);
        Row("All manuals", Word(now.ShowManual));
        Row("Panel's own pages", Word(now.ShowPanelManuals));
        Row("Application's pages", Word(now.ShowProjectManuals));
        Row("Language", now.ManualLanguage.ToString().ToLowerInvariant());

        static string Word(bool value) => value ? "show" : "hide";

        static bool? ShowOrHide(string? value, string name) => value?.ToLowerInvariant() switch
        {
            null => null,
            "show" => true,
            "hide" => false,
            _ => throw new InvalidOperationException($"{name} is show or hide."),
        };
    }

    /// <summary>Masks the secrets that older versions wrote to the operation log.</summary>
    private static async Task RedactLogAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        await SuperAdminInitializer.InitializeAsync(services, ct);
        var classifier = services.GetRequiredService<SuperAdminRequestClassifier>();
        var isDry = Flag(args, "--dry-run");
        var (found, last) = (0, 0L);
        while (true)
        {
            await using var db = await services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync(ct);
            var part = await db.OperationLogs.Where(l => l.Id > last).OrderBy(l => l.Id).Take(500).ToListAsync(ct);
            if (part.Count == 0)
            {
                break;
            }

            last = part[^1].Id;
            foreach (var entry in part)
            {
                var (input, query) = (CleanInput(entry), CleanQuery(entry.QueryString));
                if (input == entry.Input && query == entry.QueryString)
                {
                    continue;
                }

                found++;
                (entry.Input, entry.QueryString) = (input, query);
            }

            if (!isDry)
            {
                await db.SaveChangesAsync(ct);
            }
        }

        Out.WriteLine(isDry
            ? $"superadmin: {found} operation log entries hold a secret."
            : $"superadmin: {found} operation log entries masked.");

        string? CleanInput(Domain.SaOperationLog entry)
        {
            var input = entry.Input;
            var codes = entry.Path.Contains("two-factor", StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(input))
            {
                return input;
            }

            try
            {
                var before = JsonNode.Parse(input);
                var after = Secrets.Clean(before, null, name => classifier.ShouldRedact(name) || (codes && name.Equals("code", StringComparison.OrdinalIgnoreCase)));
                return JsonNode.DeepEquals(Older(before), Older(after)) ? input : after!.ToJsonString(Secrets.Json);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
            {
                // Cut off, so its parts can't be told from each other.
                return SecretText().IsMatch(input) ? new JsonObject { ["input"] = Secrets.Mask }.ToJsonString(Secrets.Json) : input;
            }
        }

        string? CleanQuery(string? query) => query is null or "" ? query : "?" + string.Join('&', query.TrimStart('?').Split('&').Select(pair =>
        {
            var at = pair.IndexOf('=', StringComparison.Ordinal);
            return at > 0 && pair[(at + 1)..] is not ("" or "***" or Secrets.Mask) && classifier.ShouldRedact(Uri.UnescapeDataString(pair[..at])) ? pair[..(at + 1)] + Secrets.Mask : pair;
        }));

        // Older versions masked with ***.
        static JsonNode? Older(JsonNode? node) => JsonNode.Parse((node?.ToJsonString(Secrets.Json) ?? "null").Replace("\"***\"", "\"" + Secrets.Mask + "\"", StringComparison.Ordinal));
    }

    private static void Row(string name, string value) => Out.WriteLine($"  {name,-20} {value}");

    private static bool? OnOrOff(string[] args, string name) => Option(args, name)?.ToLowerInvariant() switch
    {
        "on" => true,
        "off" => false,
        null when !Flag(args, name) => null,
        _ => throw new InvalidOperationException($"{name} is on or off."),
    };

    private static bool Confirm(string question)
    {
        if (Captured.Value is not null)
        {
            throw new InvalidOperationException("A page can't ask you to confirm this. Add --force.");
        }

        Err.Write(question + " [y/N] ");
        return Console.In.ReadLine()?.Trim().ToLowerInvariant() is "y" or "yes";
    }
}
