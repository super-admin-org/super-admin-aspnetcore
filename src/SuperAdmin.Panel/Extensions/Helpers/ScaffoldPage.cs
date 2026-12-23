using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SuperAdmin.Panel.Internal;

namespace SuperAdmin.Panel.Extensions;

/// <summary>Writes an entity class and its resource from a list of fields.</summary>
internal sealed partial class ScaffoldPage(Helpers helpers)
{
    /// <summary>The types of a field: the word on the page, the C# type, and what the class needs besides it.</summary>
    private static readonly (string Word, Type Type, string Code, string? Attribute, string? Start)[] Types =
    {
        ("string", typeof(string), "string", "[MaxLength(255)]", "\"\""),
        ("text", typeof(string), "string", null, "\"\""),
        ("int", typeof(int), "int", null, null),
        ("long", typeof(long), "long", null, null),
        ("decimal", typeof(decimal), "decimal", "[Precision(18, 2)]", null),
        ("double", typeof(double), "double", null, null),
        ("bool", typeof(bool), "bool", null, null),
        ("DateTime", typeof(DateTime), "DateTime", null, null),
        ("DateTimeOffset", typeof(DateTimeOffset), "DateTimeOffset", null, null),
        ("DateOnly", typeof(DateOnly), "DateOnly", null, null),
        ("TimeOnly", typeof(TimeOnly), "TimeOnly", null, null),
        ("Guid", typeof(Guid), "Guid", null, null),
    };

    private static readonly string[] Keys = { "int", "long", "Guid" };

    private sealed record Field(string Name, int Type, bool Optional);

    private sealed class Input
    {
        public string Name { get; init; } = "";

        public string Table { get; init; } = "";

        public string Context { get; init; } = "";

        public string Key { get; init; } = "int";

        public string Fields { get; init; } = "";

        public bool Stamps { get; init; } = true;

        public bool Overwrite { get; init; }
    }

    private sealed record Output(string EntityPath, string Entity, string ResourcePath, string Resource, IReadOnlyList<string> Notes, IReadOnlyList<(string Text, string Code)> Steps, bool Written);

    [GeneratedRegex(@"^(?<name>\S+?)\s*[\s:]\s*(?<type>[A-Za-z]+)(?<optional>\?)?$")]
    private static partial Regex FieldLine();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,62}$")]
    private static partial Regex TableName();

    private static bool IsAllowed(PanelContext context) => context.Get<IHostEnvironment>().IsDevelopment();

    public Task ShowAsync(PanelContext context) => ShowAsync(context, new Input(), null, null);

    public async Task RunAsync(PanelContext context)
    {
        if (!IsAllowed(context))
        {
            PanelResponse.Redirect(context, "helpers/scaffold", "The scaffold only writes files in the Development environment.", isError: true);
            return;
        }

        var form = await context.Http.Request.ReadFormAsync(context.Cancelled);
        var input = new Input
        {
            Name = form["name"].ToString().Trim(),
            Table = form["table"].ToString().Trim(),
            Context = form["context"].ToString(),
            Key = form["key"].ToString(),
            Fields = form["fields"].ToString(),
            Stamps = form.ContainsKey("stamps"),
            Overwrite = form.ContainsKey("overwrite"),
        };
        try
        {
            var output = await MakeAsync(context, input, form["action"].ToString() == "write");
            await ShowAsync(context, input, output, null);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            await ShowAsync(context, input, null, error.Message);
        }
    }

    private async Task<Output> MakeAsync(PanelContext context, Input input, bool write)
    {
        if (!MakeFiles.TypeName().IsMatch(input.Name))
        {
            throw new InvalidOperationException("The name must be the name of a class, such as BlogPost.");
        }

        if (input.Table.Length > 0 && !TableName().IsMatch(input.Table))
        {
            throw new InvalidOperationException("The table's name may have letters, digits and underscores, such as blog_posts.");
        }

        if (!Keys.Contains(input.Key))
        {
            throw new InvalidOperationException("Choose the type of the key.");
        }

        var contextType = Contexts().FirstOrDefault(t => t.FullName == input.Context)
            ?? throw new InvalidOperationException("Choose the DbContext.");
        var fields = Parse(input);
        var root = MakeFiles.RootNamespace();
        var set = ResourceWriter.Plural(input.Name);

        await using var scope = context.Get<IServiceScopeFactory>().CreateAsyncScope();
        await using var db = Helpers.Open(scope.ServiceProvider, contextType);
        if (db.Model.GetEntityTypes().Any(e => e.ClrType.Name == input.Name))
        {
            throw new InvalidOperationException($"{contextType.Name} has an entity {input.Name} already. Write its resource with the command make-resource {input.Name}.");
        }

        // The resource comes from the same writer as make-resource, which reads an EF Core model. The entity isn't compiled yet, so
        // a class with the same properties stands in for it.
        var type = Emit(root + ".Models", input, fields);
        var builder = new ModelBuilder(ConventionSet.CreateConventionSet(db));
        builder.Entity(type, entity =>
        {
            foreach (var field in fields.Where(f => Types[f.Type].Word == "text"))
            {
                entity.Property(field.Name).HasMaxLength(100_000);
            }
        });
        var model = (Microsoft.EntityFrameworkCore.Metadata.IModel)builder.FinalizeModel();
        var className = input.Name + "Resource";
        var (resource, notes) = ResourceWriter.Write(model.FindEntityType(type)!, contextType, root + ".Admin", className);
        resource = resource.Replace($"Written by \"superadmin make-resource {input.Name}\".", "Written by the scaffold of the panel.", StringComparison.Ordinal);

        var entityPath = Path.Combine("Models", input.Name + ".cs");
        var resourcePath = Path.Combine("Admin", className + ".cs");
        var entityCode = Entity(root + ".Models", input, fields);
        if (write)
        {
            var folder = context.Get<IHostEnvironment>().ContentRootPath;
            var files = new[] { (Path: Path.Combine(folder, entityPath), Code: entityCode), (Path: Path.Combine(folder, resourcePath), Code: resource) };
            if (!input.Overwrite && files.FirstOrDefault(f => File.Exists(f.Path)) is { Path: not null } there)
            {
                throw new InvalidOperationException($"{Path.GetRelativePath(folder, there.Path)} exists already. Tick Replace files to write it again.");
            }

            foreach (var (path, code) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, code, new UTF8Encoding(false), context.Cancelled);
            }
        }

        var steps = new List<(string, string)>
        {
            ($"Add the set to {contextType.Name}:", $"public DbSet<{input.Name}> {set} => Set<{input.Name}>();"),
            ("Make the table. With migrations:", $"dotnet ef migrations add Add{set} --context {contextType.Name}\ndotnet ef database update --context {contextType.Name}"),
            ("Add the resource to the panel in Program.cs:", $"builder.Services.AddSuperAdminPanel(panel => panel.Resource<{className}>(\"{ResourceWriter.Slug(type)}\", \"{ResourceWriter.Title(type)}\"));"),
            ("Start the application again. Then add the page to the menu, and a permission for it, on the page Commands or with:", "dotnet run -- superadmin menu\ndotnet run -- superadmin permissions"),
        };
        return new Output(entityPath, entityCode, resourcePath, resource, notes, steps, write);
    }

    private IEnumerable<Type> Contexts() => helpers.Contexts().Where(t => t.Assembly != typeof(SuperAdmin.Rbac.SuperAdminOptions).Assembly);

    private static List<Field> Parse(Input input)
    {
        var fields = new List<Field>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Id" };
        if (input.Stamps)
        {
            names.UnionWith(["CreatedAt", "UpdatedAt"]);
        }

        foreach (var line in input.Fields.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            var match = FieldLine().Match(line);
            if (!match.Success)
            {
                throw new InvalidOperationException($"\"{line}\" isn't a field. Write a name and a type, such as Title string.");
            }

            var name = match.Groups["name"].Value;
            if (!MakeFiles.TypeName().IsMatch(name) || name == input.Name)
            {
                throw new InvalidOperationException($"\"{name}\" can't be the name of a field. Start it with a capital letter, such as Title, and don't use the entity's name.");
            }

            var type = Array.FindIndex(Types, t => t.Word.Equals(match.Groups["type"].Value, StringComparison.OrdinalIgnoreCase));
            if (type < 0)
            {
                throw new InvalidOperationException($"{name} has the type \"{match.Groups["type"].Value}\". Use one of {string.Join(", ", Types.Select(t => t.Word))}.");
            }

            if (!names.Add(name))
            {
                throw new InvalidOperationException($"There is a field {name} already.");
            }

            fields.Add(new Field(name, type, match.Groups["optional"].Success));
        }

        return fields.Count > 0 ? fields : throw new InvalidOperationException("Write at least one field, such as Title string.");
    }

    private static string Entity(string ns, Input input, List<Field> fields)
    {
        var usings = new SortedSet<string>(StringComparer.Ordinal);
        if (fields.Any(f => Types[f.Type].Word == "string"))
        {
            usings.Add("System.ComponentModel.DataAnnotations");
        }

        if (input.Table.Length > 0)
        {
            usings.Add("System.ComponentModel.DataAnnotations.Schema");
        }

        if (fields.Any(f => Types[f.Type].Word == "decimal"))
        {
            usings.Add("Microsoft.EntityFrameworkCore");
        }

        var code = new StringBuilder();
        foreach (var u in usings)
        {
            code.Append("using ").Append(u).AppendLine(";");
        }

        if (usings.Count > 0)
        {
            code.AppendLine();
        }

        code.Append("namespace ").Append(ns).AppendLine(";").AppendLine();
        if (input.Table.Length > 0)
        {
            code.Append("[Table(\"").Append(input.Table).AppendLine("\")]");
        }

        code.Append("public class ").AppendLine(input.Name).AppendLine("{");
        code.Append("    public ").Append(input.Key).AppendLine(" Id { get; set; }");
        foreach (var field in fields)
        {
            var type = Types[field.Type];
            code.AppendLine();
            if (type.Attribute is not null)
            {
                code.Append("    ").AppendLine(type.Attribute);
            }

            code.Append("    public ").Append(type.Code).Append(field.Optional ? "? " : " ").Append(field.Name).Append(" { get; set; }")
                .AppendLine(field.Optional || type.Start is null ? "" : $" = {type.Start};");
        }

        if (input.Stamps)
        {
            code.AppendLine().AppendLine("    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;");
            code.AppendLine().AppendLine("    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;");
        }

        return code.AppendLine("}").ToString();
    }

    private static Type Emit(string ns, Input input, List<Field> fields)
    {
        var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("SuperAdmin.Scaffold"), AssemblyBuilderAccess.RunAndCollect).DefineDynamicModule("Scaffold");
        var type = module.DefineType(ns + "." + input.Name, TypeAttributes.Public | TypeAttributes.Class);
        type.DefineDefaultConstructor(MethodAttributes.Public);
        Property(type, "Id", Types.First(t => t.Word == input.Key).Type);
        foreach (var field in fields)
        {
            var clr = Types[field.Type].Type;
            Property(type, field.Name, field.Optional && clr.IsValueType ? typeof(Nullable<>).MakeGenericType(clr) : clr);
        }

        if (input.Stamps)
        {
            Property(type, "CreatedAt", typeof(DateTime));
            Property(type, "UpdatedAt", typeof(DateTime));
        }

        return type.CreateType();
    }

    private static void Property(TypeBuilder type, string name, Type clr)
    {
        const MethodAttributes Access = MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig;
        var field = type.DefineField($"<{name}>k__BackingField", clr, FieldAttributes.Private);
        var get = type.DefineMethod("get_" + name, Access, clr, Type.EmptyTypes);
        var il = get.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Ret);
        var set = type.DefineMethod("set_" + name, Access, null, [clr]);
        il = set.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Stfld, field);
        il.Emit(OpCodes.Ret);
        var property = type.DefineProperty(name, PropertyAttributes.None, clr, null);
        property.SetGetMethod(get);
        property.SetSetMethod(set);
    }

    private async Task ShowAsync(PanelContext context, Input input, Output? output, string? error)
    {
        if (!IsAllowed(context))
        {
            await PanelResponse.ShowAsync(context, "Scaffold", "<div class=\"alert alert-info\">The scaffold writes files into the project, so it only works in the Development environment.</div>");
            return;
        }

        var contexts = Contexts().ToList();
        var html = new StringBuilder();
        if (error is not null)
        {
            html.Append("<div class=\"alert alert-danger\" role=\"alert\">").Append(E(error)).Append("</div>");
        }

        if (contexts.Count == 0)
        {
            html.Append("<div class=\"alert alert-warning\">The application has no DbContext in its services. Register one with <code>AddDbContext</code> first.</div>");
        }

        if (output is { Written: true })
        {
            html.Append("<div class=\"alert alert-success\" role=\"status\">Wrote <code>").Append(E(output.EntityPath)).Append("</code> and <code>").Append(E(output.ResourcePath)).Append("</code>.</div>");
        }

        html.Append("<div class=\"card mb-3\"><form method=\"post\" class=\"card-body\" action=\"").Append(E(context.Url("helpers/scaffold"))).Append("\">").Append(context.AntiforgeryField())
            .Append("<div class=\"row g-3 mb-3\">")
            .Append("<div class=\"col-md-6\"><label class=\"form-label\" for=\"scaffold-name\">Entity</label><input class=\"form-control\" id=\"scaffold-name\" name=\"name\" required placeholder=\"BlogPost\" value=\"").Append(E(input.Name)).Append("\" /></div>")
            .Append("<div class=\"col-md-6\"><label class=\"form-label\" for=\"scaffold-table\">Table</label><input class=\"form-control\" id=\"scaffold-table\" name=\"table\" placeholder=\"as the DbContext names it\" value=\"").Append(E(input.Table)).Append("\" /></div>")
            .Append("<div class=\"col-md-6\"><label class=\"form-label\" for=\"scaffold-context\">DbContext</label><select class=\"form-select\" id=\"scaffold-context\" name=\"context\">");
        foreach (var type in contexts)
        {
            html.Append("<option value=\"").Append(E(type.FullName)).Append('"').Append(type.FullName == input.Context ? " selected" : "").Append('>').Append(E(type.Name)).Append("</option>");
        }

        html.Append("</select></div><div class=\"col-md-6\"><label class=\"form-label\" for=\"scaffold-key\">Key</label><select class=\"form-select\" id=\"scaffold-key\" name=\"key\">");
        foreach (var key in Keys)
        {
            html.Append("<option").Append(key == input.Key ? " selected" : "").Append('>').Append(key).Append("</option>");
        }

        html.Append("</select></div><div class=\"col-12\"><label class=\"form-label\" for=\"scaffold-fields\">Fields</label><textarea class=\"form-control font-monospace\" id=\"scaffold-fields\" name=\"fields\" rows=\"8\" spellcheck=\"false\" required placeholder=\"Title string&#10;Body text?&#10;Price decimal&#10;IsPublished bool&#10;PublishedAt DateTime?\">")
            .Append('\n').Append(E(input.Fields)).Append("</textarea><div class=\"form-text\">One on each line: a name and a type. A <code>?</code> after the type makes it optional. Types: ")
            .Append(string.Join(", ", Types.Select(t => "<code>" + t.Word + "</code>"))).Append(".</div></div></div>")
            .Append(Check("stamps", "Add CreatedAt and UpdatedAt", input.Stamps))
            .Append(Check("overwrite", "Replace files that exist", input.Overwrite))
            .Append("<div class=\"mt-3 d-flex flex-wrap gap-2\"><button type=\"submit\" class=\"btn btn-outline-primary\" name=\"action\" value=\"preview\" data-manual=\"preview\"><i class=\"icon-eye\"></i> Preview</button>")
            .Append("<button type=\"submit\" class=\"btn btn-primary\" name=\"action\" value=\"write\" data-manual=\"write\"><i class=\"icon-save\"></i> Write files</button></div></form></div>");
        if (output is not null)
        {
            if (output.Written)
            {
                html.Append("<div class=\"card mb-3\"><div class=\"card-header\">Next steps</div><div class=\"card-body\"><ol class=\"mb-0\">");
                foreach (var (text, code) in output.Steps)
                {
                    html.Append("<li>").Append(E(text)).Append("<pre class=\"small bg-body-tertiary p-2 rounded mt-1\">").Append(E(code)).Append("</pre></li>");
                }

                html.Append("</ol></div></div>");
            }

            foreach (var note in output.Notes)
            {
                html.Append("<div class=\"alert alert-info py-2\">").Append(E(note)).Append("</div>");
            }

            foreach (var (path, code) in new[] { (output.EntityPath, output.Entity), (output.ResourcePath, output.Resource) })
            {
                html.Append("<div class=\"card mb-3\"><div class=\"card-header font-monospace\">").Append(E(path)).Append("</div><div class=\"card-body\"><pre class=\"small mb-0\">").Append(E(code)).Append("</pre></div></div>");
            }
        }

        await PanelResponse.ShowAsync(context, "Scaffold", html.ToString());
    }

    private static string Check(string name, string label, bool on) =>
        $"<div class=\"form-check\"><input class=\"form-check-input\" type=\"checkbox\" id=\"scaffold-{name}\" name=\"{name}\" value=\"1\"{(on ? " checked" : "")} /><label class=\"form-check-label\" for=\"scaffold-{name}\">{label}</label></div>";

    private static string E(string? text) => PanelResponse.Encode(text);
}
