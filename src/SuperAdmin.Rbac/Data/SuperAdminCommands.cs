using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.Data;

/// <summary>The <c>superadmin</c> command line commands. See <c>RunSuperAdminCommandAsync</c>.</summary>
internal static partial class SuperAdminCommands
{
    public const string PasswordVariable = "SUPERADMIN_ADMIN_PASSWORD";

    /// <summary>Where the commands write. The console, unless <see cref="RunCapturedAsync"/> runs them for a page.</summary>
    private static readonly AsyncLocal<(TextWriter Out, TextWriter Error)?> Captured = new();

    private static TextWriter Out => Captured.Value?.Out ?? Console.Out;

    private static TextWriter Err => Captured.Value?.Error ?? Console.Error;

    public static async Task<bool> RunAsync(
        IServiceProvider services, string[] args, CancellationToken ct, IEnumerable<EndpointDataSource>? endpoints = null)
    {
        if (args.Length == 0 || !string.Equals(args[0], "superadmin", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var code = await RunCoreAsync(services, args, endpoints, ct);
        if (code != 0)
        {
            Environment.ExitCode = code;
        }

        return true;
    }

    /// <summary>
    /// Runs a command with the words after <c>superadmin</c>, such as <c>menu --dry-run</c>, and writes to the writers instead of the
    /// console. No command can ask for input. Returns the exit code: 0 done, 1 failed, 2 unknown command.
    /// </summary>
    public static async Task<int> RunCapturedAsync(
        IServiceProvider services, IReadOnlyList<string> words, TextWriter output, TextWriter error, IEnumerable<EndpointDataSource>? endpoints, CancellationToken ct)
    {
        Captured.Value = (output, error);
        try
        {
            return await RunCoreAsync(services, ["superadmin", .. words], endpoints, ct);
        }
        finally
        {
            Captured.Value = null;
        }
    }

    private static async Task<int> RunCoreAsync(IServiceProvider services, string[] args, IEnumerable<EndpointDataSource>? endpoints, CancellationToken ct)
    {
        try
        {
            switch (args.ElementAtOrDefault(1)?.ToLowerInvariant())
            {
                case "seed-admin":
                    await SeedAdminAsync(services, args, ct);
                    break;
                case "sql-script":
                    await SqlScriptAsync(services, args, ct);
                    break;
                case "reset-2fa":
                    await ResetTwoFactorAsync(services, args, ct);
                    break;
                case "create-user":
                    await CreateUserAsync(services, args, ct);
                    break;
                case "reset-password":
                    await ResetPasswordAsync(services, args, ct);
                    break;
                case "menu":
                    await MenuAsync(services, args, endpoints, ct);
                    break;
                case "permissions":
                    await PermissionsAsync(services, args, endpoints, ct);
                    break;
                case "export-seed":
                    await ExportSeedAsync(services, args, ct);
                    break;
                case "import-seed":
                    await ImportSeedAsync(services, args, ct);
                    break;
                case "template":
                    await TemplateAsync(services, args, ct);
                    break;
                case "hierarchy":
                    await HierarchyAsync(services, args, ct);
                    break;
                case "history":
                    await HistoryAsync(services, args, ct);
                    break;
                case "manual":
                    await ManualAsync(services, args, ct);
                    break;
                case "redact-log":
                    await RedactLogAsync(services, args, ct);
                    break;
                case var name when name is not null && Other(services, name) is { } command:
                    await command.RunAsync(new SuperAdminCommandContext(services, args.Skip(2).ToList(), endpoints, Out, Err), ct);
                    break;
                default:
                    Err.WriteLine("""
                        Usage: superadmin <command> [options]

                        Accounts (the password comes from SUPERADMIN_ADMIN_PASSWORD or a prompt):
                          seed-admin [--user <name>]      create the schema and an admin user
                          create-user --user <name> [--name <full name>] [--email <address>]
                                      [--roles <slug,slug>] [--parent <name>] [--must-change]
                                                          create a user
                          reset-password --user <name> [--must-change]
                                                          set a new password, unlock the user and sign them out
                          reset-2fa --user <name>         turn two-factor sign-in off for a user (lost phone)
                                                          and sign them out

                        Menu and permissions (--dry-run only lists what would be added):
                          menu [--dry-run]                add the pages that the menu does not have
                          permissions [--dry-run]         add permissions for the endpoints that have none

                        Moving to another database:
                          export-seed [--output <file>] [--users]
                                                          write permissions, roles, menu (and users) as JSON
                          import-seed --file <file>       add what this database does not have yet
                          sql-script [--output <file>]    print the SQL that creates the plugin tables

                        Look:
                          template [<name>] [--reset]     list the templates, or pick the one of every admin
                          manual [show|hide] [--super-admin show|hide] [--project show|hide]
                                 [--language english|bangla|both]
                                                          show or set the user manuals

                        Users and changes:
                          hierarchy [--enable|--disable] [--permissions on|off] [--rows on|off]
                                    [--users on|off]      show or set the user hierarchy
                          history [--prune <days>] [--force]
                                                          show the change history, or delete old entries
                          redact-log [--dry-run]          mask the secrets in old operation log entries
                        """ + OtherUsage(services));
                    return 2;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or SuperAdminValidationException or IOException)
        {
            Err.WriteLine("superadmin: " + ex.Message);
            return 1;
        }

        return 0;
    }

    private static async Task SeedAdminAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        var options = services.GetRequiredService<IOptions<SuperAdminOptions>>().Value;
        var userName = Option(args, "--user") ?? SuperAdminInitializer.AdminUserName(options);

        await SuperAdminInitializer.InitializeAsync(services, ct);

        await SuperAdminInitializer.SeedAdminCommandAsync(services, userName, NewPassword(userName), ct);
        Out.WriteLine($"superadmin: created admin user '{userName}'.");
    }

    private static async Task ResetTwoFactorAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        var userName = Option(args, "--user") ?? throw new InvalidOperationException("Name the user: superadmin reset-2fa --user <name>");
        await SuperAdminInitializer.InitializeAsync(services, ct);

        var id = await UserIdAsync(services, userName, ct);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<UserAdminService>().ResetTwoFactorAsync(AccessSnapshot.System, id, ct);
        Out.WriteLine($"superadmin: two-factor sign-in is off for '{userName}', and their sessions are signed out.");
    }

    private static async Task SqlScriptAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        var script = services.GenerateSuperAdminSqlScript();
        var output = Option(args, "--output");
        if (output is null)
        {
            Out.Write(script);
            return;
        }

        await File.WriteAllTextAsync(output, script, new UTF8Encoding(false), ct);
        Err.WriteLine($"superadmin: wrote {output}");
    }

    private static async Task<int> UserIdAsync(IServiceProvider services, string userName, CancellationToken ct)
    {
        await using var db = await services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync(ct);
        var normalized = SaUser.Normalize(userName);
        return await db.Users.Where(u => u.NormalizedUserName == normalized).Select(u => (int?)u.Id).FirstOrDefaultAsync(ct)
               ?? throw new InvalidOperationException($"No user named '{userName}'.");
    }

    private static string NewPassword(string userName)
    {
        var password = Environment.GetEnvironmentVariable(PasswordVariable);
        if (string.IsNullOrEmpty(password) && Captured.Value is not null)
        {
            throw new InvalidOperationException($"This command needs a password, and a page can't ask for one. Run it on the server, or set {PasswordVariable} there.");
        }

        if (string.IsNullOrEmpty(password))
        {
            password = ReadPassword($"Password for '{userName}': ");
            if (!Console.IsInputRedirected && ReadPassword("Repeat the password: ") != password)
            {
                throw new InvalidOperationException("The passwords do not match.");
            }
        }

        return password;
    }

    private static ISuperAdminCommand? Other(IServiceProvider services, string name) =>
        services.GetServices<ISuperAdminCommand>().FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    private static string OtherUsage(IServiceProvider services)
    {
        var commands = services.GetServices<ISuperAdminCommand>().ToList();
        return commands.Count == 0
            ? ""
            : "\nMore commands:\n" + string.Join("\n", commands.Select(c => "  " + c.Usage.Trim().Replace("\n", "\n  ")));
    }

    private static async Task TemplateAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        await SuperAdminInitializer.InitializeAsync(services, ct);
        var templates = services.GetRequiredService<SuperAdminTemplates>();
        var settings = services.GetRequiredService<Settings.IPanelSettings>();
        var name = args.Skip(2).FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
        if (Flag(args, "--reset"))
        {
            await settings.SaveTemplateAsync(AccessSnapshot.System, null, ct);
            Out.WriteLine($"superadmin: the panel uses the default template, {templates.DefaultName}, again.");
            return;
        }

        if (name is not null)
        {
            if (templates.Find(name) is null)
            {
                throw new InvalidOperationException($"There is no template \"{name}\". Run \"superadmin template\" for the list.");
            }

            await settings.SaveTemplateAsync(AccessSnapshot.System, name, ct);
            Out.WriteLine($"superadmin: the panel uses {templates.Resolve(name).Name} now.");
            return;
        }

        var current = await settings.GetAsync(ct);
        foreach (var t in templates.All)
        {
            var marks = new List<string>();
            if (string.Equals(t.Name, current.Template, StringComparison.OrdinalIgnoreCase))
            {
                marks.Add("active");
            }

            if (string.Equals(t.Name, templates.DefaultName, StringComparison.OrdinalIgnoreCase))
            {
                marks.Add("default");
            }

            Out.WriteLine($"{(marks.Contains("active") ? "*" : " ")} {t.Name,-20} {t.DisplayName}{(marks.Count > 0 ? " (" + string.Join(", ", marks) + ")" : "")}");
        }
    }

    private static bool Flag(string[] args, string name) => args.Contains(name, StringComparer.OrdinalIgnoreCase);

    private static string? Option(string[] args, string name)
    {
        var index = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    /// <summary>Reads a line without echoing it (falls back to a plain read when input is redirected).</summary>
    private static string ReadPassword(string prompt)
    {
        Err.Write(prompt);
        if (Console.IsInputRedirected)
        {
            return Console.In.ReadLine() ?? "";
        }

        var buffer = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Err.WriteLine();
                return buffer.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (buffer.Length > 0)
                {
                    buffer.Length--;
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                buffer.Append(key.KeyChar);
            }
        }
    }
}
