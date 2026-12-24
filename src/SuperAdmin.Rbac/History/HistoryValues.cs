using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore.Metadata;
using SuperAdmin.Rbac.Authorization;

namespace SuperAdmin.Rbac.History;

/// <summary>Turns the values of a row into the JSON of the change history, and back.</summary>
internal static class HistoryValues
{
    /// <summary>What stands in place of a value that is too large or can't be written.</summary>
    public const string NotKept = "*****-not-kept-*****";

    private const int MostBytes = 65536;

    public static JsonNode? Write(IProperty property, object? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value.GetType().IsEnum)
        {
            return JsonValue.Create(value.ToString());
        }

        if (Simple(value, out var node))
        {
            return node;
        }

        try
        {
            if (property.GetValueConverter()?.ConvertToProvider(value) is { } provided && Simple(provided, out node))
            {
                return node;
            }

            return JsonSerializer.SerializeToNode(value, value.GetType(), Secrets.Json) is { } json && json.ToJsonString().Length <= MostBytes ? json : JsonValue.Create(NotKept);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or InvalidCastException)
        {
            return JsonValue.Create(NotKept);
        }
    }

    /// <summary>The value for the property. Throws a <see cref="FormatException"/> when the text no longer fits its type.</summary>
    public static object? Read(IProperty property, JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        try
        {
            var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            if (Simple(type, node, out var value))
            {
                return value;
            }

            if (property.GetValueConverter() is { } converter
                && Simple(Nullable.GetUnderlyingType(converter.ProviderClrType) ?? converter.ProviderClrType, node, out var provided))
            {
                return converter.ConvertFromProvider(provided);
            }

            return node.Deserialize(type, Secrets.Json);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or InvalidCastException
                                       or ArgumentException or OverflowException or FormatException or IndexOutOfRangeException)
        {
            throw new FormatException(ex.Message, ex);
        }
    }

    /// <summary>Whether the value was left out: a secret, or a value that could not be kept.</summary>
    public static bool IsLeftOut(JsonNode? node) => IsMasked(node) || (node is JsonValue v && v.TryGetValue<string>(out var text) && text == NotKept);

    /// <summary>Whether the value is a secret, or JSON that holds one.</summary>
    public static bool IsMasked(JsonNode? node) =>
        node is not null && node.ToJsonString(Secrets.Json).Contains(Secrets.Mask, StringComparison.Ordinal);

    /// <summary>
    /// Whether two values are the same for the column. A database may round a time to seconds and a number to the column's scale.
    /// </summary>
    public static bool AreSame(IProperty property, JsonNode? a, JsonNode? b)
    {
        if (a is null || b is null)
        {
            // Oracle reads '' back as NULL.
            return a is null && b is null || Text(a ?? b).Length == 0;
        }

        if (Text(a) == Text(b))
        {
            return true;
        }

        try
        {
            return (Read(property, a), Read(property, b)) switch
            {
                (DateTime x, DateTime y) => (x - y).Duration() < TimeSpan.FromSeconds(1),
                (DateTimeOffset x, DateTimeOffset y) => (x - y).Duration() < TimeSpan.FromSeconds(1),
                (TimeSpan x, TimeSpan y) => (x - y).Duration() < TimeSpan.FromSeconds(1),
                (TimeOnly x, TimeOnly y) => (x.ToTimeSpan() - y.ToTimeSpan()).Duration() < TimeSpan.FromSeconds(1),
                (decimal x, decimal y) => Math.Abs(x - y) < (decimal)Math.Pow(10, -(property.GetScale() ?? 2)),
                (double x, double y) => Math.Abs(x - y) <= Math.Max(Math.Abs(x), Math.Abs(y)) * 1e-9,
                (float x, float y) => Math.Abs(x - y) <= Math.Max(Math.Abs(x), Math.Abs(y)) * 1e-5,
                _ => false,
            };
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>The value as an admin reads it.</summary>
    public static string Text(JsonNode? node) =>
        node is null ? "" : node is JsonValue v && v.TryGetValue<string>(out var text) ? text : node.ToJsonString(Secrets.Json);

    public static JsonObject Object(string? json) => Parse(json) as JsonObject ?? new JsonObject();

    /// <summary>The keys of a change of links.</summary>
    public static IReadOnlyList<string> Keys(string? json) => (Parse(json) as JsonArray)?.Select(Text).ToList() ?? new List<string>();

    /// <summary>A key as text. The parts of a composite key are separated by commas.</summary>
    public static string Key(IReadOnlyList<IProperty> properties, Func<IProperty, object?> value)
    {
        var parts = properties.Select(p => Text(Write(p, value(p)))).ToList();
        return parts.Count == 1
            ? parts[0]
            : string.Join(',', parts.Select(p => p.Replace("%", "%25", StringComparison.Ordinal).Replace(",", "%2C", StringComparison.Ordinal)));
    }

    /// <summary>The values of a key that <see cref="Key"/> wrote, or null when it doesn't fit.</summary>
    public static IReadOnlyList<object?>? ReadKey(IReadOnlyList<IProperty> properties, string text)
    {
        var parts = properties.Count == 1
            ? new[] { text }
            : text.Split(',').Select(p => p.Replace("%2C", ",", StringComparison.Ordinal).Replace("%25", "%", StringComparison.Ordinal)).ToArray();
        if (parts.Length != properties.Count)
        {
            return null;
        }

        try
        {
            return parts.Select((p, i) => Read(properties[i], JsonValue.Create(p))).ToList();
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static JsonNode? Parse(string? json)
    {
        try
        {
            return string.IsNullOrEmpty(json) ? null : JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool Simple(object value, out JsonNode? node)
    {
        var c = CultureInfo.InvariantCulture;
        node = value switch
        {
            string s => JsonValue.Create(s),
            bool b => JsonValue.Create(b),
            byte or sbyte or short or ushort or int or uint or long => JsonValue.Create(Convert.ToInt64(value, c)),
            ulong u => JsonValue.Create(u),
            decimal m => JsonValue.Create(m),
            double d => double.IsFinite(d) ? JsonValue.Create(d) : JsonValue.Create(d.ToString(c)),
            float f => float.IsFinite(f) ? JsonValue.Create(f) : JsonValue.Create(f.ToString(c)),
            char ch => JsonValue.Create(ch.ToString()),
            Guid g => JsonValue.Create(g.ToString()),
            DateTime t => JsonValue.Create(t.ToString("O", c)),
            DateTimeOffset t => JsonValue.Create(t.ToString("O", c)),
            DateOnly t => JsonValue.Create(t.ToString("O", c)),
            TimeOnly t => JsonValue.Create(t.ToString("O", c)),
            TimeSpan t => JsonValue.Create(t.ToString("c", c)),
            byte[] bytes => JsonValue.Create(bytes.Length <= MostBytes ? Convert.ToBase64String(bytes) : NotKept),
            Uri uri => JsonValue.Create(uri.OriginalString),
            _ => null,
        };
        return node is not null;
    }

    private static bool Simple(Type type, JsonNode node, out object? value)
    {
        var c = CultureInfo.InvariantCulture;
        var text = Text(node);
        value = type switch
        {
            _ when type.IsEnum => Enum.Parse(type, text),
            _ when type == typeof(string) => text,
            _ when type == typeof(bool) => bool.Parse(text),
            _ when type == typeof(double) => double.Parse(text, c),
            _ when type == typeof(float) => float.Parse(text, c),
            _ when type == typeof(char) => text[0],
            _ when type.IsPrimitive || type == typeof(decimal) => Convert.ChangeType(decimal.Parse(text, NumberStyles.Float, c), type, c),
            _ when type == typeof(Guid) => Guid.Parse(text),
            _ when type == typeof(DateTime) => DateTime.Parse(text, c, DateTimeStyles.RoundtripKind),
            _ when type == typeof(DateTimeOffset) => DateTimeOffset.Parse(text, c, DateTimeStyles.RoundtripKind),
            _ when type == typeof(DateOnly) => DateOnly.Parse(text, c),
            _ when type == typeof(TimeOnly) => TimeOnly.Parse(text, c),
            _ when type == typeof(TimeSpan) => TimeSpan.Parse(text, c),
            _ when type == typeof(byte[]) => Convert.FromBase64String(text),
            _ when type == typeof(Uri) => new Uri(text, UriKind.RelativeOrAbsolute),
            _ => null,
        };
        return value is not null;
    }
}
