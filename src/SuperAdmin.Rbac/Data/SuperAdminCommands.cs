using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.Data;

/// <summary>The <c>superadmin</c> command line commands. See <c>RunSuperAdminCommandAsync</c>.</summary>
internal static class SuperAdminCommands
{
    public const string PasswordVariable = "SUPERADMIN_ADMIN_PASSWORD";

    public static async Task<bool> RunAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        if (args.Length == 0 || !string.Equals(args[0], "superadmin", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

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
                default:
                    Console.Error.WriteLine("""
                        Usage:
                          superadmin seed-admin [--user <name>]    create the schema and an admin user
                                                                   (password from SUPERADMIN_ADMIN_PASSWORD or a prompt)
                          superadmin sql-script [--output <file>]  print the SQL that creates the plugin tables
                          superadmin reset-2fa --user <name>       turn two-factor sign-in off for a user (lost phone)
                                                                   and sign them out
                        """);
                    Environment.ExitCode = 2;
                    break;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or SuperAdminValidationException or IOException)
        {
            Console.Error.WriteLine("superadmin: " + ex.Message);
            Environment.ExitCode = 1;
        }

        return true;
    }

    private static async Task SeedAdminAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        var options = services.GetRequiredService<IOptions<SuperAdminOptions>>().Value;
        var userName = Option(args, "--user") ?? SuperAdminInitializer.AdminUserName(options);

        await SuperAdminInitializer.InitializeAsync(services, ct);

        var password = Environment.GetEnvironmentVariable(PasswordVariable);
        if (string.IsNullOrEmpty(password))
        {
            password = ReadPassword($"Password for '{userName}': ");
            if (!Console.IsInputRedirected && ReadPassword("Repeat the password: ") != password)
            {
                throw new InvalidOperationException("The passwords do not match.");
            }
        }

        await SuperAdminInitializer.SeedAdminCommandAsync(services, userName, password, ct);
        Console.WriteLine($"superadmin: created admin user '{userName}'.");
    }

    private static async Task ResetTwoFactorAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        var userName = Option(args, "--user") ?? throw new InvalidOperationException("Name the user: superadmin reset-2fa --user <name>");
        await SuperAdminInitializer.InitializeAsync(services, ct);

        int? id;
        await using (var db = await services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync(ct))
        {
            var normalized = SaUser.Normalize(userName);
            id = await db.Users.Where(u => u.NormalizedUserName == normalized).Select(u => (int?)u.Id).FirstOrDefaultAsync(ct);
        }

        if (id is null)
        {
            throw new InvalidOperationException($"No user named '{userName}'.");
        }

        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<UserAdminService>().ResetTwoFactorAsync(AccessSnapshot.System, id.Value, ct);
        Console.WriteLine($"superadmin: two-factor sign-in is off for '{userName}', and their sessions are signed out.");
    }

    private static async Task SqlScriptAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        var script = services.GenerateSuperAdminSqlScript();
        var output = Option(args, "--output");
        if (output is null)
        {
            Console.Out.Write(script);
            return;
        }

        await File.WriteAllTextAsync(output, script, new UTF8Encoding(false), ct);
        Console.Error.WriteLine($"superadmin: wrote {output}");
    }

    private static string? Option(string[] args, string name)
    {
        var index = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    /// <summary>Reads a line without echoing it (falls back to a plain read when input is redirected).</summary>
    private static string ReadPassword(string prompt)
    {
        Console.Error.Write(prompt);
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
                Console.Error.WriteLine();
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
