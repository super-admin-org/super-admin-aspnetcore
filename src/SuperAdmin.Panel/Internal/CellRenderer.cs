using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Html;
using SuperAdmin.Rbac.Authentication;

namespace SuperAdmin.Panel.Internal;

/// <summary>Writes the cells of a list, as markup for the page and as text for an export.</summary>
internal sealed partial class CellRenderer<T>
    where T : class
{
    private static readonly JsonSerializerOptions JsonLook = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // the page and the export escape the text themselves
        ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles,
    };

    private const int MostQrCodes = 1000;

    private static readonly ConcurrentDictionary<string, string> QrCodes = new();

    private readonly string _pathBase;
    private readonly string _filesUrl;
    private readonly bool _canEdit;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<PanelOption>> _options;

    /// <param name="pathBase">Base path of the application.</param>
    /// <param name="filesUrl">Where files without a full URL are.</param>
    /// <param name="canEdit">The admin may change cells.</param>
    /// <param name="options">The loaded choices of the columns, by their key.</param>
    public CellRenderer(string pathBase, string filesUrl, bool canEdit, IReadOnlyDictionary<string, IReadOnlyList<PanelOption>> options)
    {
        _pathBase = pathBase;
        _filesUrl = filesUrl;
        _canEdit = canEdit;
        _options = options;
    }

    /// <summary>The cell as text without its look, for an export. A number stays a plain number.</summary>
    public string Text(GridColumn<T> column, T row)
    {
        var value = column.Read(row);
        if (column.Content is { } content)
        {
            return Plain(content(row));
        }

        if (column.Path is null)
        {
            return Plain(value);
        }

        return value is null ? ""
            : column.Look is CellLook.Json or CellLook.Table && value is not string ? JsonSerializer.Serialize(value, JsonLook)
            : column.TextFormat is null || ValueText.IsNumber(value.GetType()) ? Shown(column, value)
            : Formatted(column, value);
    }

    public string Html(GridColumn<T> column, T row)
    {
        var value = column.Read(row);
        var body = Body(column, row, value);
        var isBlank = body.Length == 0;

        if (!isBlank && column.Href?.Invoke(row) is { Length: > 0 } href)
        {
            body = $"<a href=\"{ValueText.Encode(ValueText.AppUrl(href, _pathBase))}\">{body}</a>";
        }

        if (!isBlank)
        {
            body = ValueText.Encode(column.Before) + body + ValueText.Encode(column.After);
            if (column.IsSecret)
            {
                body = $"<button type=\"button\" class=\"sa-secret\" data-sa-secret title=\"Show\" aria-label=\"Show\">••••••</button><span hidden>{body}</span>";
            }
        }

        if (_canEdit && column.Edit != CellEdit.None)
        {
            body = Editor(column, row, value, body);
        }

        if (isBlank && column.ExpandContent is null && column.Dialog is null)
        {
            return body;
        }

        var text = column.IsCopyable || column.HasQrCode ? Text(column, row) : "";
        if (column.IsCopyable)
        {
            body += $" <button type=\"button\" class=\"sa-cell-button\" data-sa-copy=\"{ValueText.Encode(text)}\" title=\"Copy\" aria-label=\"Copy\"><i class=\"icon-copy\"></i></button>";
        }

        if (column.HasQrCode)
        {
            body += Opener("modal", column.Title, "icon-qrcode", "QR code", $"<div class=\"sa-qr\">{QrOf(text)}<div>{ValueText.Encode(text)}</div></div>");
        }

        if (column.ExpandContent is { } expand)
        {
            body = $"{(isBlank ? "Show" : body)} {Opener("expand", column.Title, "icon-chevron-down", "Show more", ValueText.Html(expand(row)))}";
        }

        if (column.Dialog is { } dialog)
        {
            body = $"{(isBlank ? "Show" : body)} {Opener("modal", dialog.Title, "icon-window-maximize", dialog.Title, ValueText.Html(dialog.Content(row)))}";
        }

        return body;
    }

    /// <summary>A sum for the row below the list.</summary>
    public static string Total(GridColumn<T> column, decimal total) =>
        column.TotalFormat is { } format
            ? ValueText.Html(format(total))
            : ValueText.Encode(column.Before + (column.TextFormat is null ? Trim(total) : total.ToString(column.TextFormat, CultureInfo.CurrentCulture)) + column.After);

    private static string Trim(decimal number) => number.ToString("0.############", CultureInfo.InvariantCulture);

    private static string Opener(string kind, string title, string icon, string label, string content) =>
        $"<button type=\"button\" class=\"sa-cell-button\" data-sa-{kind} data-title=\"{ValueText.Encode(title)}\" title=\"{ValueText.Encode(label)}\" aria-label=\"{ValueText.Encode(label)}\"><i class=\"{icon}\"></i></button><template>{content}</template>";

    /// <summary>The same rows show again and again, so their codes are kept, but never without a limit.</summary>
    private static string QrOf(string text)
    {
        if (QrCodes.Count >= MostQrCodes)
        {
            QrCodes.Clear();
        }

        return QrCodes.GetOrAdd(text, Qr);
    }

    private static string Qr(string text)
    {
        try
        {
            return QrCode.Encode(text).ToSvg();
        }
        catch (ArgumentException)
        {
            return "This text is too long for a QR code.";
        }
    }

    private string Body(GridColumn<T> column, T row, object? value)
    {
        if (column.Content is { } content)
        {
            var made = content(row);
            return made is IHtmlContent ? ValueText.Html(made)
                : column.Look == CellLook.Label ? Badge(ValueText.Show(made), column.LabelColor!(row, value))
                : Cut(column, ValueText.Show(made));
        }

        if (column.Path is null)
        {
            return value is IHtmlContent ? ValueText.Html(value) : Cut(column, ValueText.Show(value));
        }

        if (value is null or "")
        {
            return "";
        }

        switch (column.Look)
        {
            case CellLook.Label:
                return string.Join(' ', Items(value).Select(item => Badge(Shown(column, item), column.LabelColor!(row, item))));
            case CellLook.Image:
                return string.Join(' ', Items(value).Select(item => ValueText.Encode(FileUrl(column, item)))
                    .Select(url => $"<a href=\"{url}\" data-sa-image><img src=\"{url}\" class=\"sa-thumb\" alt=\"\" loading=\"lazy\" /></a>"));
            case CellLook.File or CellLook.Download:
                var icon = column.Look == CellLook.File ? "icon-file" : "icon-download";
                var how = column.Look == CellLook.File ? "target=\"_blank\" rel=\"noopener\"" : "download";
                return string.Join("<br />", Items(value).Select(item =>
                    $"<a href=\"{ValueText.Encode(FileUrl(column, item))}\" {how}><i class=\"{icon}\"></i> {ValueText.Encode(FileName(item))}</a>"));
            case CellLook.Progress:
                var number = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                var percent = Math.Clamp(number / column.FullAt * 100, 0, 100).ToString("0.#", CultureInfo.InvariantCulture);
                return $"<span class=\"sa-progress\" title=\"{ValueText.Encode(ValueText.Show(value))}\"><progress value=\"{percent}\" max=\"100\" aria-label=\"{ValueText.Encode(column.Title)}\"></progress><span>{percent}%</span></span>";
            case CellLook.FileSize:
                return ValueText.Encode(ValueText.FileSize(Convert.ToDouble(value, CultureInfo.InvariantCulture)));
            case CellLook.Html:
                return ValueText.Show(value);
            case CellLook.Json:
                return AsJson(value) is { } json ? $"<pre class=\"sa-pre\">{ValueText.Encode(JsonSerializer.Serialize(json, JsonLook))}</pre>" : Cut(column, ValueText.Show(value));
            case CellLook.Table:
                return AsJson(value) is { } data ? Table(data) : Cut(column, ValueText.Show(value));
        }

        if (value is bool yes && column.Words is null && column.TextFormat is null)
        {
            return yes ? "<i class=\"icon-check text-success\" role=\"img\" aria-label=\"Yes\"></i>" : "<i class=\"icon-times text-danger\" role=\"img\" aria-label=\"No\"></i>";
        }

        if (value is IEnumerable and not string and not byte[])
        {
            return string.Join(' ', Items(value).Select(item => Badge(Shown(column, item), null)));
        }

        return Cut(column, Formatted(column, value));
    }

    private static string Cut(GridColumn<T> column, string text)
    {
        if (column.MostCharacters is not { } most || text.Length <= most)
        {
            return ValueText.Encode(text);
        }

        var characters = new StringInfo(text);
        return characters.LengthInTextElements <= most
            ? ValueText.Encode(text)
            : $"<span title=\"{ValueText.Encode(text)}\">{ValueText.Encode(characters.SubstringByTextElements(0, most).TrimEnd())}…</span>";
    }

    private static string Badge(string text, string? color) =>
        $"<span class=\"badge text-bg-{(string.IsNullOrWhiteSpace(color) ? "secondary" : ValueText.Encode(color.Trim()))}\">{ValueText.Encode(text)}</span>";

    /// <summary>The value in the column's words: the text of Using, or the label of an option.</summary>
    private string Shown(GridColumn<T> column, object? value) =>
        column.Words?.Invoke(value)
        ?? (_options.TryGetValue(column.Key, out var options) && value is not IEnumerable or string
            ? options?.FirstOrDefault(o => Equals(o.Value, value) || ValueText.Write(o.Value) == ValueText.Write(value))?.Label
            : null)
        ?? ValueText.Show(value);

    private string Formatted(GridColumn<T> column, object value) =>
        column.TextFormat is { } format && value is IFormattable formattable && column.Words is null
            ? formattable.ToString(format, CultureInfo.CurrentCulture)
            : Shown(column, value);

    private static IEnumerable<object?> Items(object value) => value is IEnumerable list and not string and not byte[] ? list.Cast<object?>().Where(i => i is not null) : new[] { value };

    private string FileUrl(GridColumn<T> column, object? item)
    {
        var url = ValueText.Show(item);
        var isWhole = url.StartsWith('/') || url.StartsWith("~/", StringComparison.Ordinal) || ValueText.SafeUrl(url) == "#" || url.Contains("://", StringComparison.Ordinal);
        return ValueText.AppUrl(isWhole ? url : (column.Folder ?? _filesUrl).TrimEnd('/') + "/" + url, _pathBase);
    }

    private static string FileName(object? item)
    {
        var url = ValueText.Show(item).Split('?', '#')[0].TrimEnd('/');
        return Uri.UnescapeDataString(url[(url.LastIndexOf('/') + 1)..]);
    }

    private static string Plain(object? content) =>
        content is IHtmlContent ? WebUtility.HtmlDecode(Tag().Replace(ValueText.Html(content), " ")).Trim() : ValueText.Show(content);

    private static JsonElement? AsJson(object value)
    {
        try
        {
            return value switch
            {
                JsonElement element => element,
                JsonDocument document => document.RootElement,
                string text => JsonSerializer.Deserialize<JsonElement>(text),
                _ => JsonSerializer.SerializeToElement(value, value.GetType(), JsonLook),
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A list of objects has a row for each and a column for each name. An object has a row for each name.</summary>
    private static string Table(JsonElement data)
    {
        var html = new StringBuilder("<table class=\"table table-sm table-bordered sa-cell-table\">");
        if (data.ValueKind == JsonValueKind.Array)
        {
            var rows = data.EnumerateArray().ToList();
            var names = rows.Where(r => r.ValueKind == JsonValueKind.Object).SelectMany(r => r.EnumerateObject().Select(p => p.Name)).Distinct().ToList();
            if (names.Count > 0)
            {
                html.Append("<thead><tr>").AppendJoin("", names.Select(n => $"<th>{ValueText.Encode(n)}</th>")).Append("</tr></thead>");
            }

            html.Append("<tbody>");
            foreach (var row in rows)
            {
                html.Append("<tr>").Append(row.ValueKind == JsonValueKind.Object
                    ? string.Concat(names.Select(n => $"<td>{(row.TryGetProperty(n, out var cell) ? Cell(cell) : "")}</td>"))
                    : $"<td>{Cell(row)}</td>").Append("</tr>");
            }
        }
        else if (data.ValueKind == JsonValueKind.Object)
        {
            html.Append("<tbody>").AppendJoin("", data.EnumerateObject().Select(p => $"<tr><th>{ValueText.Encode(p.Name)}</th><td>{Cell(p.Value)}</td></tr>"));
        }
        else
        {
            return Cell(data);
        }

        return html.Append("</tbody></table>").ToString();

        static string Cell(JsonElement cell) => ValueText.Encode(cell.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => "",
            JsonValueKind.String => cell.GetString(),
            _ => cell.GetRawText(),
        });
    }

    private string Editor(GridColumn<T> column, T row, object? value, string body)
    {
        var label = ValueText.Encode(column.Title);
        switch (column.Edit)
        {
            case CellEdit.Order:
                return $"<span class=\"text-nowrap\"><button type=\"button\" class=\"sa-cell-button\" data-sa-move=\"up\" title=\"Move up\" aria-label=\"Move up\"><i class=\"icon-arrow-up\"></i></button>"
                       + "<button type=\"button\" class=\"sa-cell-button\" data-sa-move=\"down\" title=\"Move down\" aria-label=\"Move down\"><i class=\"icon-arrow-down\"></i></button></span>";
            case CellEdit.Switch:
                var isGroup = column.Path is null;
                return string.Concat(column.EditFields.Select(field =>
                {
                    var on = field.Property.PropertyInfo?.GetValue(row) is true ? "true" : "false";
                    var button = $"<button type=\"button\" class=\"sa-switch\" role=\"switch\" aria-checked=\"{on}\" aria-label=\"{ValueText.Encode(field.Label)}\" data-sa-switch=\"{ValueText.Encode(field.Property.Name)}\"></button>";
                    return isGroup ? $"<label class=\"sa-switch-line\">{button}{ValueText.Encode(field.Label)}</label>" : button;
                }));
            case CellEdit.Select:
                return $"<select class=\"form-select form-select-sm sa-cell-select\" data-sa-select=\"{ValueText.Encode(ValueText.Write(value))}\" aria-label=\"{label}\"><option selected>{ValueText.Encode(value is null ? "" : Shown(column, value))}</option></select>";
        }

        var kind = column.Edit.ToString().ToLowerInvariant();
        var type = column.EditFields[0].Property.ClrType;
        var values = column.Edit == CellEdit.Checkbox && value is not null
            ? JsonSerializer.Serialize(Items(value).Select(ValueText.Write))
            : ValueText.Write(value);
        return $"<span class=\"sa-cell-edit\" data-sa-edit=\"{kind}\" data-type=\"{InputType(type, value)}\" data-value=\"{ValueText.Encode(values)}\" role=\"button\" tabindex=\"0\" title=\"Change\" aria-label=\"Change {label}\">"
               + $"<span>{body}</span> <i class=\"icon-pen\" aria-hidden=\"true\"></i></span>";
    }

    private static string InputType(Type type, object? value)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return ValueText.IsNumber(type) ? "number"
            : type == typeof(DateOnly) ? "date"
            : type == typeof(DateTime) ? "datetime-local"
            : type == typeof(TimeOnly) ? "time"
            : "text";
    }

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();
}
