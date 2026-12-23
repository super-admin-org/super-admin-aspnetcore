using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Html;

namespace SuperAdmin.Panel.Internal;

/// <summary>Turns values into text for the page, for a form and for a URL, and reads them back.</summary>
internal static partial class ValueText
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly ConcurrentDictionary<Enum, string> EnumLabels = new();

    public static string Encode(string? text) => WebUtility.HtmlEncode(text ?? "");

    /// <summary>The value as an admin reads it.</summary>
    public static string Show(object? value) => value switch
    {
        null => "",
        string text => text,
        bool yes => yes ? "Yes" : "No",
        Enum e => LabelOf(e),
        DateTime d => d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm", Invariant),
        DateTimeOffset d => d.ToString("yyyy-MM-dd HH:mm", Invariant),
        DateOnly d => d.ToString("yyyy-MM-dd", Invariant),
        TimeOnly t => t.ToString("HH:mm", Invariant),
        byte[] bytes => FileSize(bytes.LongLength),
        IFormattable f => f.ToString(null, Invariant),
        IEnumerable list => string.Join(", ", list.Cast<object?>().Select(Show)),
        _ => value.ToString() ?? "",
    };

    /// <summary>The value as an HTML input and a URL hold it. <see cref="TryParse"/> reads it back.</summary>
    public static string Write(object? value) => value switch
    {
        null => "",
        string text => text,
        bool yes => yes ? "true" : "false",
        Enum e => e.ToString(),
        DateTime d => d.ToString(d.Second == 0 ? "yyyy-MM-dd'T'HH:mm" : "yyyy-MM-dd'T'HH:mm:ss", Invariant),
        DateTimeOffset d => d.ToString("yyyy-MM-dd'T'HH:mm:sszzz", Invariant),
        DateOnly d => d.ToString("yyyy-MM-dd", Invariant),
        TimeOnly t => t.ToString(t.Second == 0 ? "HH:mm" : "HH:mm:ss", Invariant),
        double or float => ((IFormattable)value).ToString("R", Invariant),
        IFormattable f => f.ToString(null, Invariant),
        _ => TypeDescriptor.GetConverter(value.GetType()).ConvertToInvariantString(value) ?? "",
    };

    /// <summary>Text or markup that a function of the application returned. Only <see cref="IHtmlContent"/> is markup.</summary>
    public static string Html(object? content)
    {
        if (content is not IHtmlContent html)
        {
            return Encode(Show(content));
        }

        using var writer = new StringWriter();
        html.WriteTo(writer, HtmlEncoder.Default);
        return writer.ToString();
    }

    /// <summary>
    /// Reads text that an admin entered. An empty text is null, and is refused for a type without null, except for a string.
    /// A date without a time is the start of the day.
    /// </summary>
    public static bool TryParse(Type type, string? text, out object? value, out string problem)
    {
        var target = Nullable.GetUnderlyingType(type) ?? type;
        value = null;
        problem = "";
        text = Clean(text);
        if (target == typeof(string))
        {
            value = text;
            return true;
        }

        if (text.Length == 0)
        {
            problem = "Enter a value.";
            return target != type || !type.IsValueType;
        }

        if (target.IsEnum)
        {
            problem = "Choose one of the options.";
            return Enum.TryParse(target, text, ignoreCase: true, out value) && (Enum.IsDefined(target, value!) || target.IsDefined(typeof(FlagsAttribute)));
        }

        switch (Type.GetTypeCode(target))
        {
            case TypeCode.Boolean:
                problem = "Choose Yes or No.";
                value = text is "1" or "true" or "True" or "on";
                return (bool)value || text is "0" or "false" or "False";
            case TypeCode.SByte or TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64
                or TypeCode.Byte or TypeCode.UInt16 or TypeCode.UInt32 or TypeCode.UInt64:
                problem = "Enter a whole number.";
                if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign, Invariant, out var whole))
                {
                    return false;
                }

                try
                {
                    value = Convert.ChangeType(whole, target, Invariant);
                    return true;
                }
                catch (OverflowException)
                {
                    problem = "This number is too large or too small.";
                    return false;
                }

            case TypeCode.Decimal:
                problem = "Enter a number.";
                var ok = decimal.TryParse(text, NumberStyles.Float, Invariant, out var dec);
                value = dec;
                return ok;
            case TypeCode.Double or TypeCode.Single:
                problem = "Enter a number.";
                if (!double.TryParse(text, NumberStyles.Float, Invariant, out var number) || !double.IsFinite(number))
                {
                    return false;
                }

                value = Convert.ChangeType(number, target, Invariant);
                return true;
            case TypeCode.DateTime:
                problem = "Enter a date.";
                var isDate = DateTime.TryParse(text, Invariant, DateTimeStyles.RoundtripKind, out var date);
                value = date;
                return isDate;
        }

        if (target == typeof(Guid))
        {
            problem = "Enter a UUID.";
            var ok = Guid.TryParse(text, out var id);
            value = id;
            return ok;
        }

        if (target == typeof(DateTimeOffset))
        {
            problem = "Enter a date.";
            var ok = DateTimeOffset.TryParse(text, Invariant, DateTimeStyles.AssumeUniversal, out var date);
            value = date;
            return ok;
        }

        if (target == typeof(DateOnly))
        {
            problem = "Enter a date.";
            var ok = DateOnly.TryParse(text, Invariant, out var date);
            value = date;
            return ok;
        }

        if (target == typeof(TimeOnly))
        {
            problem = "Enter a time.";
            var ok = TimeOnly.TryParse(text, Invariant, out var time);
            value = time;
            return ok;
        }

        if (target == typeof(TimeSpan))
        {
            problem = "Enter a duration, such as 01:30:00.";
            var ok = TimeSpan.TryParse(text, Invariant, out var span);
            value = span;
            return ok;
        }

        problem = "This value can't be read.";
        var converter = TypeDescriptor.GetConverter(target);
        if (!converter.CanConvertFrom(typeof(string)))
        {
            return false;
        }

        try
        {
            value = converter.ConvertFromInvariantString(text);
            return value is not null;
        }
        catch (Exception e) when (e is FormatException or ArgumentException or NotSupportedException or OverflowException)
        {
            return false;
        }
    }

    /// <summary>Without the spaces around it, and without the character that PostgreSQL refuses in text.</summary>
    public static string Clean(string? text) => (text ?? "").Replace("\0", "", StringComparison.Ordinal).Trim();

    public static string LabelOf(Enum value) => EnumLabels.GetOrAdd(value, static e =>
        e.GetType().GetField(e.ToString())?.GetCustomAttribute<DisplayAttribute>()?.GetName() ?? Words(e.ToString()));

    public static string TitleOf(MemberInfo member) =>
        member.GetCustomAttribute<DisplayAttribute>()?.GetName()
        ?? member.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName
        ?? Words(member.Name);

    /// <summary><c>CreatedAt</c> becomes <c>Created at</c>, and <c>CategoryId</c> becomes <c>Category ID</c>.</summary>
    public static string Words(string name)
    {
        var words = WordStart().Replace(name.Replace('_', ' '), " ").Trim();
        var text = new StringBuilder();
        foreach (var word in words.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            text.Append(text.Length == 0 ? "" : " ")
                .Append(word.Equals("id", StringComparison.OrdinalIgnoreCase) ? "ID"
                    : word.Length > 1 && word.ToUpperInvariant() == word ? word
                    : text.Length == 0 ? char.ToUpperInvariant(word[0]) + word[1..]
                    : word.ToLowerInvariant());
        }

        return text.ToString();
    }

    public static string FileSize(double bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        var unit = 0;
        while (Math.Abs(bytes) >= 1024 && unit < units.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }

        return bytes.ToString(unit == 0 ? "0" : "0.#", Invariant) + " " + units[unit];
    }

    /// <summary>A link that can't run a script: a value of the database may hold <c>javascript:</c>.</summary>
    public static string SafeUrl(string url)
    {
        var end = url.IndexOfAny(new[] { ':', '/', '?', '#' });
        return end < 0 || url[end] != ':' || url[..end].Trim().ToLowerInvariant() is "http" or "https" or "mailto" or "tel" ? url : "#";
    }

    /// <summary>Puts the application's base path before a URL that starts with <c>/</c> or <c>~/</c>.</summary>
    public static string AppUrl(string url, string pathBase)
    {
        url = SafeUrl(url.StartsWith("~/", StringComparison.Ordinal) ? url[1..] : url);
        return url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal) ? pathBase + url : url;
    }

    /// <summary>The name of a type as C# writes it, such as <c>decimal?</c> or <c>List&lt;string&gt;</c>.</summary>
    public static string TypeName(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } inner)
        {
            return TypeName(inner) + "?";
        }

        var name = Type.GetTypeCode(type) switch
        {
            TypeCode.Boolean => "bool",
            TypeCode.Int32 => "int",
            TypeCode.Int64 => "long",
            TypeCode.Int16 => "short",
            TypeCode.Byte => "byte",
            TypeCode.Decimal => "decimal",
            TypeCode.Double => "double",
            TypeCode.Single => "float",
            TypeCode.String => "string",
            _ => null,
        };
        return name ?? (type.IsGenericType
            ? type.Name[..type.Name.IndexOf('`')] + "<" + string.Join(", ", type.GetGenericArguments().Select(TypeName)) + ">"
            : type.Name);
    }

    public static bool IsNumber(Type type) => Type.GetTypeCode(Nullable.GetUnderlyingType(type) ?? type) is >= TypeCode.SByte and <= TypeCode.Decimal && !(Nullable.GetUnderlyingType(type) ?? type).IsEnum;

    public static bool IsWhole(Type type) => IsNumber(type) && Type.GetTypeCode(Nullable.GetUnderlyingType(type) ?? type) < TypeCode.Single;

    public static bool IsDate(Type type) => (Nullable.GetUnderlyingType(type) ?? type) is var t && (t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(DateOnly));

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex WordStart();
}
