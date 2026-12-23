using Microsoft.AspNetCore.Routing;

namespace SuperAdmin.Rbac;

/// <summary>
/// A <c>superadmin</c> command line command of another package or of the application, run by
/// <c>RunSuperAdminCommandAsync</c>. Register it with <c>services.TryAddEnumerable(ServiceDescriptor.Singleton&lt;ISuperAdminCommand, MyCommand&gt;())</c>.
/// </summary>
public interface ISuperAdminCommand
{
    /// <summary>The word after <c>superadmin</c>, such as <c>make-resource</c>. The package's own commands win over a command with the same name.</summary>
    string Name { get; }

    /// <summary>The command's lines in the usage text, such as <c>make-resource &lt;Entity&gt;   write a resource class</c>.</summary>
    string Usage { get; }

    /// <summary>
    /// Runs the command. Throw <see cref="InvalidOperationException"/> (or <see cref="Management.SuperAdminValidationException"/>)
    /// with a message for the user: it is printed and the exit code becomes 1.
    /// </summary>
    Task RunAsync(SuperAdminCommandContext context, CancellationToken ct);
}

/// <summary>What a <see cref="ISuperAdminCommand"/> gets: the services, the arguments and where to write.</summary>
public sealed class SuperAdminCommandContext
{
    private readonly TextWriter? _out;
    private readonly TextWriter? _error;

    /// <summary>Made by <c>RunSuperAdminCommandAsync</c>; tests of a command can make one with writers of their own.</summary>
    public SuperAdminCommandContext(
        IServiceProvider services,
        IReadOnlyList<string> arguments,
        IEnumerable<EndpointDataSource>? endpoints = null,
        TextWriter? output = null,
        TextWriter? error = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(arguments);
        Services = services;
        Arguments = arguments;
        Endpoints = endpoints ?? Array.Empty<EndpointDataSource>();
        _out = output;
        _error = error;
    }

    /// <summary>The application's root services. Create a scope for scoped services such as a DbContext.</summary>
    public IServiceProvider Services { get; }

    /// <summary>The words after the command's name.</summary>
    public IReadOnlyList<string> Arguments { get; }

    /// <summary>The application's endpoints, when <c>RunSuperAdminCommandAsync</c> was called on a <c>WebApplication</c>.</summary>
    public IEnumerable<EndpointDataSource> Endpoints { get; }

    /// <summary>Where the command writes what it did: the console unless the context was made with another writer.</summary>
    public TextWriter Out => _out ?? Console.Out;

    /// <summary>Where the command writes warnings.</summary>
    public TextWriter Error => _error ?? Console.Error;

    /// <summary>The words that are not options (<c>--name value</c>) or the names of <paramref name="flags"/>.</summary>
    public IReadOnlyList<string> Positional(params string[] flags)
    {
        var words = new List<string>();
        for (var i = 0; i < Arguments.Count; i++)
        {
            if (!Arguments[i].StartsWith("--", StringComparison.Ordinal))
            {
                words.Add(Arguments[i]);
            }
            else if (!flags.Contains(Arguments[i], StringComparer.OrdinalIgnoreCase))
            {
                i++;
            }
        }

        return words;
    }

    /// <summary>The value after <c>--name</c>, or null.</summary>
    public string? Option(string name)
    {
        var index = Arguments.ToList().FindIndex(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < Arguments.Count ? Arguments[index + 1] : null;
    }

    /// <summary>Whether the arguments have <c>--name</c>.</summary>
    public bool Flag(string name) => Arguments.Contains(name, StringComparer.OrdinalIgnoreCase);
}
