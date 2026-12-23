using Microsoft.AspNetCore.Http;

namespace SuperAdmin.Panel.Internal;

/// <summary>What the URL of a list asks for, and links to the same list with one thing changed.</summary>
internal sealed class ListState
{
    public const string Search = "q";
    public const string Sort = "sort";
    public const string Page = "page";
    public const string Size = "size";
    public const string Tab = "tab";
    public const string Columns = "cols";
    public const string FilterPrefix = "f.";

    private readonly List<KeyValuePair<string, string>> _values = new();
    private readonly string _path;

    public ListState(HttpRequest request, string listPath)
    {
        _path = listPath;
        foreach (var (key, values) in request.Query)
        {
            if (key is Search or Sort or Page or Size or Tab or Columns || key.StartsWith(FilterPrefix, StringComparison.Ordinal))
            {
                _values.AddRange(values.Select(v => KeyValuePair.Create(key, ValueText.Clean(v))));
            }
        }
    }

    public string Get(string key) => _values.FirstOrDefault(v => v.Key == key).Value ?? "";

    public bool Has(string key) => _values.Any(v => v.Key == key);

    public string[] All(string key) => _values.Where(v => v.Key == key && v.Value.Length > 0).Select(v => v.Value).Distinct().ToArray();

    public int Number(string key) => int.TryParse(Get(key), out var number) ? number : 0;

    /// <summary>The same list with other values for one key, on its first page.</summary>
    public string Url(string key, params string[] values) => Build(_path, _values.Where(v => v.Key != key && v.Key != Page).Concat(values.Where(v => v.Length > 0).Select(v => KeyValuePair.Create(key, v))));

    /// <summary>The list without the search, the tab and the filters. The order, the size and the columns stay.</summary>
    public string ClearedUrl() => Build(_path, _values.Where(v => v.Key is Sort or Size or Columns));

    /// <summary>Another page of the resource, such as the export, for the same rows of all pages.</summary>
    public string UrlOf(string path, params (string Key, string Value)[] more) => Build(path, _values.Where(v => v.Key != Page).Concat(more.Select(m => KeyValuePair.Create(m.Key, m.Value))));

    /// <summary>The values that a form of the list must send along: all but the ones it has inputs for.</summary>
    public IEnumerable<KeyValuePair<string, string>> Others(Func<string, bool> own) => _values.Where(v => v.Value.Length > 0 && v.Key != Page && !own(v.Key));

    private static string Build(string path, IEnumerable<KeyValuePair<string, string>> values)
    {
        var query = string.Join('&', values.Where(v => v.Value.Length > 0 || v.Key == Columns).Select(v => Uri.EscapeDataString(v.Key) + "=" + Uri.EscapeDataString(v.Value)));
        return query.Length == 0 ? path : path + "?" + query;
    }
}
