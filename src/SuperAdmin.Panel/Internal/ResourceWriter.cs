using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace SuperAdmin.Panel.Internal;

/// <summary>
/// Writes the C# source of a resource from the EF Core model of an entity: a list with sorting, search and filters,
/// a detail page and a form. The code is a start that the developer changes; it only uses the public API.
/// </summary>
internal sealed partial class ResourceWriter
{
    private static readonly string[] LabelNames = { "Name", "Title", "Label", "DisplayName", "FullName", "UserName", "Email", "Code", "Sku", "Slug" };
    private static readonly string[] OrderNames = { "Position", "Order", "SortOrder", "Sort", "Ordering", "Rank", "Sequence" };
    private static readonly string[] StampNames = { "CreatedAt", "UpdatedAt", "DeletedAt", "CreatedOn", "UpdatedOn", "ModifiedAt", "Created", "Updated", "Modified" };
    private static readonly string[] LongTextNames = { "Description", "Body", "Content", "Notes", "Note", "Text", "Summary", "Comment", "Message", "Bio", "About" };
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal",
        "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
        "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object",
        "operator", "out", "override", "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
        "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong",
        "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
    };

    private const int VisibleColumns = 8;

    private readonly IEntityType _entity;
    private readonly Type _context;
    private readonly string _x;
    private readonly List<string> _notes = new();

    private ResourceWriter(IEntityType entity, Type context)
    {
        _entity = entity;
        _context = context;
        _x = Variable(entity.ClrType, null);
    }

    /// <summary>Why fields were left out, for the command's output.</summary>
    public IReadOnlyList<string> Notes => _notes;

    [GeneratedRegex("password|passwd|secret|token|apikey|api_key", RegexOptions.IgnoreCase)]
    private static partial Regex SecretName();

    /// <summary>The source of the resource class, and why fields were left out.</summary>
    public static (string Code, IReadOnlyList<string> Notes) Write(IEntityType entity, Type context, string ns, string className)
    {
        var writer = new ResourceWriter(entity, context);
        return (writer.Source(ns, className), writer.Notes);
    }

    /// <summary><c>products</c> for <c>Product</c>, <c>blog-posts</c> for <c>BlogPost</c>.</summary>
    public static string Slug(Type entity) => string.Join('-', Words(Plural(entity.Name)).Select(w => w.ToLowerInvariant()));

    /// <summary><c>Products</c> for <c>Product</c>, <c>Blog posts</c> for <c>BlogPost</c>.</summary>
    public static string Title(Type entity)
    {
        var words = Words(Plural(entity.Name)).Select((w, i) => i == 0 ? w : w.ToLowerInvariant()).ToList();
        return string.Join(' ', words);
    }

    private string Source(string ns, string className)
    {
        var type = _entity.ClrType;
        var keys = _entity.FindPrimaryKey()?.Properties.Where(p => p.PropertyInfo is not null).ToList() ?? new();
        var hasKey = keys.Count > 0 && keys.Count == _entity.FindPrimaryKey()!.Properties.Count;
        var tree = hasKey && keys.Count == 1 ? TreeOf() : null;

        var body = new StringBuilder();
        WriteGrid(body, keys, tree);
        if (tree is not null)
        {
            body.AppendLine();
            WriteTree(body, tree.Value);
        }

        if (hasKey)
        {
            body.AppendLine();
            WriteShow(body);
            body.AppendLine();
            WriteForm(body, keys, tree);
        }
        else
        {
            _notes.Add($"{type.Name} has no primary key, so the resource has only a list: rows without a key can't be opened, changed or deleted.");
        }

        var usings = new SortedSet<string>(StringComparer.Ordinal) { "SuperAdmin.Panel" };
        foreach (var other in new[] { type.Namespace, _context.Namespace })
        {
            if (!string.IsNullOrEmpty(other) && other != ns)
            {
                usings.Add(other);
            }
        }

        var code = new StringBuilder();
        foreach (var u in usings)
        {
            code.Append("using ").Append(u).AppendLine(";");
        }

        code.AppendLine();
        code.Append("namespace ").Append(ns).AppendLine(";");
        code.AppendLine();
        code.AppendLine("/// <summary>");
        code.Append("/// The admin pages of ").Append(Title(type).ToLowerInvariant()).Append(": ")
            .Append(hasKey ? "the list, the detail page and the form." : "the list.").AppendLine();
        code.Append("/// Written by \"superadmin make-resource ").Append(type.Name).AppendLine("\". Change it as you like: see https://super-admin.org/dotnet/resources.");
        code.AppendLine("/// </summary>");
        code.Append("public sealed class ").Append(className).Append(" : Resource<").Append(TypeName(type)).Append(", ").Append(TypeName(_context)).AppendLine(">");
        code.AppendLine("{");
        code.Append(body);
        code.AppendLine("}");
        return code.ToString();
    }

    private void WriteGrid(StringBuilder s, IReadOnlyList<IProperty> keys, (IProperty Parent, IProperty Order, IProperty Title)? tree)
    {
        var x = _x;
        s.Append("    protected override void Grid(Grid<").Append(TypeName(_entity.ClrType)).AppendLine("> grid)");
        s.AppendLine("    {");
        var order = tree is null ? OrderOf() : null;
        if (order is not null)
        {
            s.AppendLine("        // The admin drags the rows into an order.");
            s.Append("        grid.Sortable(").Append(x).Append(" => ").Append(x).Append('.').Append(Id(order.Name)).AppendLine(");");
            s.AppendLine();
        }

        var shown = 0;
        var searchable = 0;
        var label = LabelOf(_entity);
        foreach (var field in Fields())
        {
            if (field.Property == order || (tree is not null && field.Property == tree.Value.Parent))
            {
                continue;
            }

            string? line;
            if (field.Reference is { } reference)
            {
                var related = LabelOf(reference.TargetEntityType);
                line = related is null
                    ? $"grid.Column({x} => {x}.{Id(field.Property!.Name)}).Sortable()"
                    : $"grid.Column({x} => {x}.{Id(reference.Name)}!.{Id(related.Name)}, \"{Spaced(reference.Name)}\").Sortable()";
            }
            else if (field.Many is { } many)
            {
                var target = many.TargetEntityType;
                var related = LabelOf(target);
                if (related is null)
                {
                    continue;
                }

                var y = Variable(target.ClrType, x);
                line = $"grid.Column({x} => {x}.{Id(many.Name)}.Select({y} => {y}.{Id(related.Name)}), \"{Spaced(many.Name)}\").Label()";
            }
            else
            {
                var p = field.Property!;
                if (SecretName().IsMatch(p.Name))
                {
                    _notes.Add($"{p.Name} looks secret, so the list doesn't show it.");
                    continue;
                }

                line = $"grid.Column({x} => {x}.{Id(p.Name)})" + ColumnLook(p, p == label || (searchable < 2 && Under(p) == typeof(string) && !IsLongText(p)), ref searchable);
            }

            var hide = field.Property is { } q && field.Reference is null && IsLongText(q);
            if (!hide)
            {
                shown++;
            }

            s.Append("        ").Append(line).Append(hide || shown > VisibleColumns ? ".Hide()" : "").AppendLine(";");
        }

        WriteFilters(s);
        s.AppendLine("    }");
    }

    private string ColumnLook(IProperty p, bool search, ref int searchable)
    {
        var type = Under(p);
        var look = new StringBuilder();
        if (IsList(p.ClrType))
        {
            return ".Label()";
        }

        look.Append(".Sortable()");
        if (type == typeof(string))
        {
            if (search)
            {
                look.Append(".Searchable()");
                searchable++;
            }

            if (IsLongText(p))
            {
                look.Append(".Limit(60)");
            }
        }
        else if (type == typeof(bool))
        {
            look.Append(".Switch()");
        }
        else if (type.IsEnum)
        {
            look.Append(".Label()");
        }
        else if (type == typeof(decimal) || type == typeof(double) || type == typeof(float))
        {
            look.Append(".Format(\"N2\")");
        }
        else if (type == typeof(DateTime) || type == typeof(DateTimeOffset))
        {
            look.Append(".Format(\"yyyy-MM-dd HH:mm\")");
        }

        return look.ToString();
    }

    private void WriteFilters(StringBuilder s)
    {
        var x = _x;
        var lines = new List<string>();
        var label = LabelOf(_entity);
        if (label is not null)
        {
            lines.Add($"filter.Like({x} => {x}.{Id(label.Name)});");
        }

        foreach (var field in Fields())
        {
            if (field.Reference is { } reference && field.Property is { } fk && LabelOf(reference.TargetEntityType) is { } related
                && SetOf(reference.TargetEntityType.ClrType) is { } set && reference.TargetEntityType.FindPrimaryKey()?.Properties is [{ PropertyInfo: not null } key]
                && reference.TargetEntityType != _entity)
            {
                var y = Variable(reference.TargetEntityType.ClrType, "c");
                lines.Add($"filter.Equal({x} => {x}.{Id(fk.Name)}, \"{Spaced(reference.Name)}\")");
                lines.Add($"    .Options(c => c.Get<{TypeName(_context)}>().{Id(set)}.OrderBy({y} => {y}.{Id(related.Name)}).Select({y} => new PanelOption({y}.{Id(key.Name)}, {y}.{Id(related.Name)})));");
            }
            else if (field.Property is { } p && field.Reference is null && !SecretName().IsMatch(p.Name))
            {
                var type = Under(p);
                if (type.IsEnum)
                {
                    lines.Add($"filter.In({x} => {x}.{Id(p.Name)});");
                }
                else if (type == typeof(bool))
                {
                    lines.Add($"filter.Equal({x} => {x}.{Id(p.Name)});");
                }
                else if (type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly))
                {
                    lines.Add($"filter.Between({x} => {x}.{Id(p.Name)});");
                }
            }
        }

        if (lines.Count == 0)
        {
            return;
        }

        s.AppendLine();
        s.AppendLine("        grid.Filter(filter =>");
        s.AppendLine("        {");
        foreach (var line in lines)
        {
            s.Append("            ").AppendLine(line);
        }

        s.AppendLine("        });");
    }

    private void WriteTree(StringBuilder s, (IProperty Parent, IProperty Order, IProperty Title) tree)
    {
        var x = _x;
        s.Append("    protected override void Tree(Tree<").Append(TypeName(_entity.ClrType)).AppendLine("> tree)");
        s.AppendLine("    {");
        s.AppendLine("        // The rows show as a tree in place of the list. The admin drags them, then presses Save order.");
        s.Append("        tree.Parent(").Append(x).Append(" => ").Append(x).Append('.').Append(Id(tree.Parent.Name))
            .Append(").Order(").Append(x).Append(" => ").Append(x).Append('.').Append(Id(tree.Order.Name))
            .Append(").Title(").Append(x).Append(" => ").Append(x).Append('.').Append(Id(tree.Title.Name)).AppendLine(");");
        s.AppendLine("    }");
    }

    private void WriteShow(StringBuilder s)
    {
        var x = _x;
        s.Append("    protected override void Show(Show<").Append(TypeName(_entity.ClrType)).AppendLine("> show)");
        s.AppendLine("    {");
        var manies = new List<INavigation>();
        foreach (var field in Fields())
        {
            if (field.Reference is { } reference)
            {
                if (LabelOf(reference.TargetEntityType) is { } related)
                {
                    s.Append("        show.Field(").Append(x).Append(" => ").Append(x).Append('.').Append(Id(reference.Name)).Append("!.").Append(Id(related.Name))
                        .Append(", \"").Append(Spaced(reference.Name)).AppendLine("\");");
                }
                else
                {
                    s.Append("        show.Field(").Append(x).Append(" => ").Append(x).Append('.').Append(Id(field.Property!.Name)).AppendLine(");");
                }
            }
            else if (field.Many is { } many)
            {
                if (LabelOf(many.TargetEntityType) is { } related)
                {
                    var y = Variable(many.TargetEntityType.ClrType, x);
                    s.Append("        show.Field(").Append(x).Append(" => ").Append(x).Append('.').Append(Id(many.Name)).Append(".Select(").Append(y).Append(" => ")
                        .Append(y).Append('.').Append(Id(related.Name)).Append("), \"").Append(Spaced(many.Name)).AppendLine("\").Label();");
                }
            }
            else if (field.Property is { } p && !SecretName().IsMatch(p.Name))
            {
                var look = IsList(p.ClrType) ? ".Label()" : Under(p).IsEnum ? ".Label()" : "";
                s.Append("        show.Field(").Append(x).Append(" => ").Append(x).Append('.').Append(Id(p.Name)).Append(')').Append(look).AppendLine(";");
            }
        }

        foreach (var navigation in _entity.GetNavigations().Where(n => n.IsCollection && !n.IsOnDependent && n.PropertyInfo is not null))
        {
            manies.Add(navigation);
        }

        foreach (var many in manies)
        {
            var child = many.TargetEntityType;
            var childLabel = LabelOf(child);
            var columns = child.GetProperties()
                .Where(p => p.PropertyInfo is not null && !p.IsShadowProperty() && p.ClrType != typeof(byte[]) && !SecretName().IsMatch(p.Name)
                    && !many.ForeignKey.Properties.Contains(p) && !IsComplex(p.ClrType) && !IsLongText(p) && !IsList(p.ClrType))
                .OrderBy(p => p.IsPrimaryKey() ? 0 : p == childLabel ? 1 : 2)
                .ThenBy(p => Order(p.PropertyInfo!))
                .Take(5)
                .ToList();
            if (columns.Count == 0)
            {
                continue;
            }

            var y = Variable(child.ClrType, x);
            s.AppendLine();
            s.Append("        show.Many(").Append(x).Append(" => ").Append(x).Append('.').Append(Id(many.Name)).Append(", \"").Append(Spaced(many.Name)).AppendLine("\", rows =>");
            s.AppendLine("        {");
            foreach (var column in columns)
            {
                s.Append("            rows.Column(").Append(y).Append(" => ").Append(y).Append('.').Append(Id(column.Name)).Append(')')
                    .Append(Under(column).IsEnum || IsList(column.ClrType) ? ".Label()" : ".Sortable()").AppendLine(";");
            }

            s.AppendLine("        });");
        }

        s.AppendLine("    }");
    }

    private void WriteForm(StringBuilder s, IReadOnlyList<IProperty> keys, (IProperty Parent, IProperty Order, IProperty Title)? tree)
    {
        var x = _x;
        s.Append("    protected override void Form(Form<").Append(TypeName(_entity.ClrType)).AppendLine("> form)");
        s.AppendLine("    {");
        var order = tree?.Order ?? OrderOf();
        var written = 0;
        foreach (var field in Fields())
        {
            string? line = null;
            if (field.Reference is { } reference)
            {
                var fk = field.Property!;
                if (tree is not null && fk == tree.Value.Parent)
                {
                    line = $"form.TreeParent({x} => {x}.{Id(fk.Name)})";
                }
                else if (LabelOf(reference.TargetEntityType) is { } related && reference.TargetEntityType != _entity)
                {
                    var y = Variable(reference.TargetEntityType.ClrType, x);
                    line = $"form.BelongsTo({x} => {x}.{Id(reference.Name)}, {y} => {y}.{Id(related.Name)})";
                }
                else
                {
                    line = $"form.Number({x} => {x}.{Id(fk.Name)})";
                }
            }
            else if (field.Many is { } many)
            {
                if (LabelOf(many.TargetEntityType) is { } related)
                {
                    var y = Variable(many.TargetEntityType.ClrType, x);
                    line = $"form.BelongsToMany({x} => {x}.{Id(many.Name)}, {y} => {y}.{Id(related.Name)})";
                }
            }
            else if (field.Property is { } p)
            {
                if (p == order)
                {
                    continue;
                }

                if (tree is not null && p == tree.Value.Parent)
                {
                    s.Append("        form.TreeParent(").Append(x).Append(" => ").Append(x).Append('.').Append(Id(p.Name)).AppendLine(");");
                    written++;
                    continue;
                }

                if (keys.Contains(p) && p.ValueGenerated != ValueGenerated.Never)
                {
                    continue;
                }

                if (p.ValueGenerated != ValueGenerated.Never && StampNames.Contains(p.Name))
                {
                    continue;
                }

                if (StampNames.Contains(p.Name))
                {
                    _notes.Add($"{p.Name} looks like a time the application sets, so the form leaves it out.");
                    continue;
                }

                line = Input(p);
            }

            if (line is not null)
            {
                s.Append("        ").Append(line).AppendLine(";");
                written++;
            }
        }

        if (written == 0)
        {
            s.AppendLine("        form.DisableCreate();");
        }

        s.AppendLine("    }");
    }

    private string? Input(IProperty p)
    {
        var x = _x;
        var name = p.Name;
        var type = Under(p);
        var target = $"{x} => {x}.{Id(name)}";
        if (IsList(p.ClrType))
        {
            return ListItem(p.ClrType) == typeof(string) ? $"form.Tags({target})" : Skip(p, "it is a list of values that the form can't change");
        }

        if (type == typeof(string))
        {
            var lower = name.ToLowerInvariant();
            if (lower.Contains("password"))
            {
                return $"form.Password({target})";
            }

            if (SecretName().IsMatch(name))
            {
                return Skip(p, "it looks secret");
            }

            return lower switch
            {
                _ when lower.Contains("email") => $"form.Email({target})",
                _ when lower.EndsWith("url") || lower.Contains("website") || lower == "link" => $"form.Url({target})",
                _ when lower.Contains("phone") || lower.Contains("mobile") => $"form.Phone({target})",
                _ when lower is "color" or "colour" || lower.EndsWith("color") || lower.EndsWith("colour") => $"form.Color({target})",
                _ when lower is "photo" or "image" or "avatar" or "picture" or "logo" or "cover" || lower.EndsWith("image") || lower.EndsWith("photo") => $"form.Image({target})",
                _ when lower is "file" or "attachment" or "document" || lower.EndsWith("file") => $"form.File({target})",
                _ when IsLongText(p) => $"form.Textarea({target})",
                _ => $"form.Text({target})",
            };
        }

        if (type == typeof(bool))
        {
            return $"form.Switch({target})";
        }

        if (type.IsEnum)
        {
            return $"form.Select({target})";
        }

        if (type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte)
            || type == typeof(uint) || type == typeof(ulong) || type == typeof(ushort) || type == typeof(sbyte))
        {
            return $"form.Number({target})";
        }

        if (type == typeof(decimal) || type == typeof(double) || type == typeof(float))
        {
            return $"form.Decimal({target})";
        }

        if (type == typeof(DateTime) || type == typeof(DateTimeOffset))
        {
            return $"form.Datetime({target})";
        }

        if (type == typeof(DateOnly))
        {
            return $"form.Date({target})";
        }

        if (type == typeof(TimeOnly) || type == typeof(TimeSpan))
        {
            return $"form.Time({target})";
        }

        if (type == typeof(Guid) || type == typeof(char))
        {
            return $"form.Text({target})";
        }

        return Skip(p, $"the form has no input for {type.Name}");
    }

    private string? Skip(IProperty p, string why)
    {
        _notes.Add($"The form leaves out {p.Name}: {why}.");
        return null;
    }

    /// <summary>The properties of the entity in their order, with the relationships next to their foreign keys.</summary>
    private IEnumerable<(IProperty? Property, INavigation? Reference, INavigationBase? Many)> Fields()
    {
        var references = _entity.GetNavigations().Where(n => !n.IsCollection && n.IsOnDependent && n.PropertyInfo is not null && n.ForeignKey.Properties.Count == 1).ToList();
        var properties = _entity.GetProperties()
            .Where(p => p.PropertyInfo is not null && !p.IsShadowProperty() && p.ClrType != typeof(byte[]) && !(p.IsConcurrencyToken && p.ValueGenerated == ValueGenerated.OnAddOrUpdate))
            .OrderBy(p => Order(p.PropertyInfo!))
            .ToList();
        foreach (var p in properties)
        {
            var reference = references.FirstOrDefault(n => n.ForeignKey.Properties[0] == p);
            if (reference is null && IsComplex(p.ClrType))
            {
                _notes.Add($"{p.Name} is a value of type {p.ClrType.Name}, so the resource leaves it out.");
                continue;
            }

            yield return (p, reference, null);
        }

        foreach (var many in _entity.GetSkipNavigations().Where(n => n.PropertyInfo is not null))
        {
            yield return (null, null, many);
        }
    }

    private static int Order(PropertyInfo property)
    {
        // The order of the declaration, with the properties of base classes first.
        var depth = 0;
        for (var t = property.DeclaringType; t?.BaseType is not null; t = t.BaseType)
        {
            depth++;
        }

        return (100 - depth) * 100000 + property.MetadataToken % 100000;
    }

    private (IProperty Parent, IProperty Order, IProperty Title)? TreeOf()
    {
        var key = _entity.FindPrimaryKey()!.Properties[0];
        var parent = _entity.GetForeignKeys()
            .FirstOrDefault(fk => fk.PrincipalEntityType == _entity && fk.Properties.Count == 1 && fk.Properties[0].IsNullable && fk.Properties[0].PropertyInfo is not null)
            ?.Properties[0]
            ?? _entity.GetProperties().FirstOrDefault(p => p.PropertyInfo is not null && p.IsNullable && Under(p) == Under(key)
                && p.Name is "ParentId" or "ParentID" or "Parent_Id" or "ParentKey");
        var order = OrderOf();
        var title = LabelOf(_entity);
        return parent is not null && order is not null && title is not null ? (parent, order, title) : null;
    }

    private IProperty? OrderOf() =>
        _entity.GetProperties().FirstOrDefault(p => p.PropertyInfo is not null && OrderNames.Contains(p.Name, StringComparer.OrdinalIgnoreCase)
            && Under(p) is var t && (t == typeof(int) || t == typeof(long) || t == typeof(short)) && !p.IsKey());

    private static IProperty? LabelOf(IEntityType entity)
    {
        var strings = entity.GetProperties()
            .Where(p => p.PropertyInfo is not null && p.ClrType == typeof(string) && !SecretName().IsMatch(p.Name))
            .ToList();
        return LabelNames.Select(n => strings.FirstOrDefault(p => string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(p => p is not null)
            ?? strings.FirstOrDefault(p => !IsLongText(p));
    }

    private string? SetOf(Type entity) =>
        _context.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>) && p.PropertyType.GetGenericArguments()[0] == entity)
            ?.Name;

    private static bool IsLongText(IProperty p) =>
        p.ClrType == typeof(string) && (LongTextNames.Contains(p.Name, StringComparer.OrdinalIgnoreCase) || p.GetMaxLength() is > 500);

    private static Type Under(IProperty p) => Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType;

    private static bool IsList(Type type) => type != typeof(string) && ListItem(type) is not null;

    private static Type? ListItem(Type type) =>
        type.IsArray ? type.GetElementType()
        : type.GetInterfaces().Append(type).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0] is { } item
          && type != typeof(string) && (item.IsPrimitive || item == typeof(string) || item.IsEnum || item == typeof(decimal) || item == typeof(Guid)) ? item
        : null;

    private static bool IsComplex(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return !(t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(DateTime) || t == typeof(DateTimeOffset)
            || t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(TimeSpan) || t == typeof(Guid) || IsList(t));
    }

    /// <summary>A lambda parameter: the first letter of the type, or another one when the outer lambda uses it.</summary>
    private static string Variable(Type type, string? outer)
    {
        var first = char.ToLowerInvariant(type.Name[0]).ToString(CultureInfo.InvariantCulture);
        if (!char.IsLetter(first[0]))
        {
            first = "x";
        }

        return first == outer ? (first == "x" ? "y" : "x") : first;
    }

    private static string TypeName(Type type) => Id(type.Name);

    private static string Id(string name) => Keywords.Contains(name) ? "@" + name : name;

    private static string Rest(string name) => string.Concat(Words(name).Skip(1).Select(w => " " + w.ToLowerInvariant()));

    private static string Spaced(string name) => Words(name).First() + Rest(name);

    private static IEnumerable<string> Words(string name) =>
        Regex.Split(name, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])").Where(w => w.Length > 0);

    internal static string Plural(string name)
    {
        if (Regex.IsMatch(name, "[^aeiou]y$"))
        {
            return name[..^1] + "ies";
        }

        if (Regex.IsMatch(name, "(s|x|z|ch|sh)$"))
        {
            return name + "es";
        }

        return name + "s";
    }
}
