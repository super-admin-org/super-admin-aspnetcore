using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SuperAdmin.Rbac.Authorization;

/// <summary>Keeps secrets out of the operation log and the change history.</summary>
internal static partial class Secrets
{
    /// <summary>What stands in place of a secret.</summary>
    public const string Mask = "*****-filtered-out-*****";

    internal static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [GeneratedRegex(@"passw|passphrase|(^|_)pwd(_|$)|secret|recovery_code|token(_|$)|api_?key|(^|_)(private|access|encryption)_key(_|$)", RegexOptions.CultureInvariant)]
    private static partial Regex Names();

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])|[^A-Za-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    /// <summary>Whether a name such as <c>Input.PrivateKey</c> or <c>recovery-code</c> is one of the usual secrets.</summary>
    public static bool IsUsualName(string name) => Names().IsMatch(Words().Replace(name, "_").ToLowerInvariant());

    /// <summary>A copy of the value without its secrets, at any depth. <paramref name="name"/> is the name of the value, or null.</summary>
    public static JsonNode? Clean(JsonNode? value, string? name, Func<string, bool> isSecret)
    {
        if (name is not null && isSecret(name) && HoldsText(value))
        {
            return JsonValue.Create(Mask);
        }

        switch (value)
        {
            case JsonObject obj:
                var clean = new JsonObject();
                foreach (var (key, child) in obj)
                {
                    clean[key] = Clean(child, key, isSecret);
                }

                CleanPairs(obj, clean, isSecret);
                return clean;
            case JsonArray array:
                return new JsonArray(array.Select(child => Clean(child, null, isSecret)).ToArray());
            case JsonValue text when text.TryGetValue<string>(out var s):
                return JsonValue.Create(CleanText(s, isSecret));
            default:
                return value?.DeepClone();
        }
    }

    /// <summary>The text, or without its secrets when it is JSON.</summary>
    public static string CleanText(string text, Func<string, bool> isSecret)
    {
        var trimmed = text.AsSpan().Trim();
        if (trimmed.Length < 2 || trimmed[0] is not ('{' or '['))
        {
            return text;
        }

        try
        {
            var before = JsonNode.Parse(text);
            var after = Clean(before, null, isSecret);
            return JsonNode.DeepEquals(before, after) ? text : after!.ToJsonString(Json);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            // Not JSON, or an object with the same key twice.
            return text;
        }
    }

    /// <summary>Switches such as "must change password" are not secrets, and an empty value holds none.</summary>
    private static bool HoldsText(JsonNode? value) => value switch
    {
        null => false,
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null => false,
            JsonValueKind.String => v.GetValue<string>() is not ("" or "true" or "false"),
            _ => true,
        },
        _ => true,
    };

    /// <summary>Masks a value that another entry names: <c>{"name":"password","value":"…"}</c> and <c>{"keys":["token"],"values":["…"]}</c>.</summary>
    private static void CleanPairs(JsonObject value, JsonObject clean, Func<string, bool> isSecret)
    {
        foreach (var key in new[] { "name", "key", "slug" })
        {
            if (Find(value, key) is { Value: JsonValue named } && named.TryGetValue<string>(out var name) && isSecret(name)
                && Find(value, "value") is { } entry && HoldsText(entry.Value))
            {
                clean[entry.Key] = Mask;
            }
        }

        if (Find(value, "keys")?.Value is JsonArray keys && Find(value, "values") is { Value: JsonArray } list && clean[list.Key] is JsonArray values)
        {
            for (var i = 0; i < Math.Min(keys.Count, values.Count); i++)
            {
                if (keys[i] is JsonValue key && key.TryGetValue<string>(out var name) && isSecret(name) && HoldsText(values[i]))
                {
                    values[i] = Mask;
                }
            }
        }
    }

    private static (string Key, JsonNode? Value)? Find(JsonObject obj, string key)
    {
        foreach (var (name, value) in obj)
        {
            if (name.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return (name, value);
            }
        }

        return null;
    }
}
