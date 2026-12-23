using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac;

namespace SuperAdmin.Panel.Internal;

/// <summary>What the two <c>make-*</c> commands share: where the file goes and its namespace.</summary>
internal static partial class MakeFiles
{
    [GeneratedRegex("^[A-Z][A-Za-z0-9]*$")]
    public static partial Regex TypeName();

    /// <summary>The namespace of the file: <c>--namespace</c>, or the application's name followed by <c>.Admin</c>.</summary>
    public static string Namespace(SuperAdminCommandContext context)
    {
        if (context.Option("--namespace") is { } given)
        {
            if (!Regex.IsMatch(given, @"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$"))
            {
                throw new InvalidOperationException($"\"{given}\" isn't a namespace, such as MyShop.Admin.");
            }

            return given;
        }

        return RootNamespace() + ".Admin";
    }

    /// <summary>The application's name as a namespace, as the .NET SDK makes it.</summary>
    public static string RootNamespace()
    {
        var name = Assembly.GetEntryAssembly()?.GetName().Name ?? "App";
        return string.Join('.', name.Split('.').Select(part => Regex.Replace(part, "[^A-Za-z0-9_]", "_")).Select(part => char.IsDigit(part[0]) ? "_" + part : part));
    }

    /// <summary>Prints the code with <c>--print</c>, or writes it to <c>--output</c> or <c>Admin/&lt;name&gt;.cs</c> of the project.</summary>
    public static bool Save(SuperAdminCommandContext context, string fileName, string code)
    {
        if (context.Flag("--print"))
        {
            context.Out.Write(code);
            return false;
        }

        var root = context.Services.GetService<IHostEnvironment>()?.ContentRootPath ?? Directory.GetCurrentDirectory();
        var path = Path.GetFullPath(context.Option("--output") ?? Path.Combine("Admin", fileName), root);
        if (File.Exists(path) && !context.Flag("--force"))
        {
            throw new InvalidOperationException($"{path} exists already. Add --force to replace it, or --output to write another file.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, code, new UTF8Encoding(false));
        context.Out.WriteLine($"superadmin: wrote {Path.GetRelativePath(root, path)}");
        return true;
    }
}

/// <summary><c>superadmin make-resource &lt;Entity&gt;</c>: writes a resource class from the EF Core model of an entity.</summary>
internal sealed class MakeResourceCommand : ISuperAdminCommand
{
    public string Name => "make-resource";

    public string Usage => """
        make-resource <Entity> [--context <DbContext>] [--namespace <ns>] [--output <file>] [--force] [--print]
                                        write a resource class (list, detail page, form) for an entity
        """;

    public Task RunAsync(SuperAdminCommandContext context, CancellationToken ct)
    {
        var name = context.Positional("--force", "--print").FirstOrDefault()
            ?? throw new InvalidOperationException("Name the entity: superadmin make-resource Product");

        using var scope = context.Services.CreateScope();
        var (entity, contextType) = Find(scope.ServiceProvider, name, context.Option("--context"));
        var className = entity.ClrType.Name + "Resource";
        var (code, notes) = ResourceWriter.Write(entity, contextType, MakeFiles.Namespace(context), className);
        var written = MakeFiles.Save(context, className + ".cs", code);
        if (written)
        {
            var slug = ResourceWriter.Slug(entity.ClrType);
            var registered = context.Services.GetService<IOptions<SuperAdminPanelOptions>>()?.Value.Resources
                .FirstOrDefault(r => PanelSite.EntityOf(r.Type) == entity.ClrType);
            if (registered is { Type: not null } other)
            {
                context.Out.WriteLine($"The panel has a resource for {entity.ClrType.Name} already: {other.Type.Name} at /{other.Slug}. Replace it with the new class, or delete the file.");
            }
            else
            {
                context.Out.WriteLine("Add it to the panel in Program.cs:");
                context.Out.WriteLine($"    builder.Services.AddSuperAdminPanel(panel => panel.Resource<{className}>(\"{slug}\", \"{ResourceWriter.Title(entity.ClrType)}\"));");
                context.Out.WriteLine("Then \"superadmin menu\" adds the list to the menu, and \"superadmin permissions\" a permission for its pages.");
            }
        }

        foreach (var note in notes)
        {
            (written ? context.Out : context.Error).WriteLine("Note: " + note);
        }

        return Task.CompletedTask;
    }

    private static (IEntityType Entity, Type Context) Find(IServiceProvider services, string name, string? contextName)
    {
        var candidates = ContextTypes(services).ToList();
        if (contextName is not null)
        {
            candidates = candidates.Where(t => string.Equals(t.Name, contextName, StringComparison.OrdinalIgnoreCase) || string.Equals(t.FullName, contextName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (candidates.Count == 0)
            {
                throw new InvalidOperationException($"The application has no DbContext named {contextName} in its services.");
            }
        }

        var found = new List<(IEntityType Entity, Type Context)>();
        var all = new List<string>();
        foreach (var type in candidates)
        {
            if (services.GetService(type) is not DbContext db)
            {
                continue;
            }

            foreach (var entity in db.Model.GetEntityTypes().Where(e => !e.IsOwned() && !e.HasSharedClrType && e.ClrType.IsClass))
            {
                all.Add(entity.ClrType.Name);
                if (string.Equals(entity.ClrType.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(entity.ClrType.FullName, name, StringComparison.OrdinalIgnoreCase))
                {
                    found.Add((entity, type));
                }
            }
        }

        return found.Count switch
        {
            1 => found[0],
            0 when all.Count == 0 => throw new InvalidOperationException("Found no DbContext in the application's services. Register yours with AddDbContext, or name it with --context."),
            0 => throw new InvalidOperationException($"No DbContext of the application has an entity named {name}. Its entities: {string.Join(", ", all.Distinct().Order().Take(40))}."),
            _ => throw new InvalidOperationException($"{name} is an entity of several DbContexts ({string.Join(", ", found.Select(f => f.Context.Name).Distinct())}). Pick one with --context."),
        };
    }

    /// <summary>The DbContext classes of the panel's resources and of the application's assembly, without the panel's own.</summary>
    private static IEnumerable<Type> ContextTypes(IServiceProvider services)
    {
        var types = new List<Type>();
        foreach (var (type, _, _) in services.GetService<IOptions<SuperAdminPanelOptions>>()?.Value.Resources ?? new())
        {
            for (var t = type; t is not null; t = t.BaseType)
            {
                if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Resource<,>))
                {
                    types.Add(t.GetGenericArguments()[1]);
                }
            }
        }

        if (Assembly.GetEntryAssembly() is { } app)
        {
            Type[] all;
            try
            {
                all = app.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                all = ex.Types.Where(t => t is not null).ToArray()!;
            }

            types.AddRange(all.Where(t => typeof(DbContext).IsAssignableFrom(t) && !t.IsAbstract && !t.ContainsGenericParameters));
        }

        return types.Distinct().Where(t => t.Assembly != typeof(SuperAdminOptions).Assembly);
    }
}

/// <summary><c>superadmin make-form &lt;Name&gt;</c>: writes a form page that saves no row, with a class for its values.</summary>
internal sealed class MakeFormCommand : ISuperAdminCommand
{
    public string Name => "make-form";

    public string Usage => """
        make-form <Name> [--namespace <ns>] [--output <file>] [--force] [--print]
                                        write a form page that hands its values to your code
        """;

    public Task RunAsync(SuperAdminCommandContext context, CancellationToken ct)
    {
        var name = context.Positional("--force", "--print").FirstOrDefault()
            ?? throw new InvalidOperationException("Name the form: superadmin make-form Announcement");
        if (!MakeFiles.TypeName().IsMatch(name))
        {
            throw new InvalidOperationException($"\"{name}\" isn't the name of a class, such as Announcement or ImportPrices.");
        }

        var ns = MakeFiles.Namespace(context);
        var slug = string.Join('-', Regex.Split(name, "(?<=[a-z0-9])(?=[A-Z])").Select(w => w.ToLowerInvariant()));
        var title = string.Join(' ', Regex.Split(name, "(?<=[a-z0-9])(?=[A-Z])").Select((w, i) => i == 0 ? w : w.ToLowerInvariant()));
        var x = char.ToLowerInvariant(name[0]).ToString();
        var code = $$"""
            using SuperAdmin.Panel;

            namespace {{ns}};

            /// <summary>The values of the form page "{{title}}". Add a property for each input.</summary>
            public sealed class {{name}}
            {
                public string Subject { get; set; } = "";

                public string? Message { get; set; }
            }

            /// <summary>
            /// A form page that saves no row: it hands the values to your code, for example to send a message or start a job.
            /// Written by "superadmin make-form {{name}}". See https://super-admin.org/dotnet/pages-and-widgets.
            /// </summary>
            public static class {{name}}Page
            {
                public static FormPage<{{name}}> Create() => new()
                {
                    Description = "Fill in the form and press Submit.",
                    Form = form =>
                    {
                        form.Text({{x}} => {{x}}.Subject).Required();
                        form.Textarea({{x}} => {{x}}.Message);
                    },
                    Handle = (context, values) =>
                    {
                        // Do the work here. Get services with context.Get<T>(). Throw PanelRefusedException to show the admin a problem.
                        return Task.FromResult<string?>($"Received \"{values.Subject}\".");
                    },
                };
            }

            """;
        if (MakeFiles.Save(context, name + "Page.cs", code))
        {
            context.Out.WriteLine("Add it to the panel in Program.cs:");
            context.Out.WriteLine($"    builder.Services.AddSuperAdminPanel(panel => panel.FormPage(\"{slug}\", \"{title}\", {name}Page.Create()));");
            context.Out.WriteLine("Then \"superadmin menu\" adds the page to the menu.");
        }

        return Task.CompletedTask;
    }
}
