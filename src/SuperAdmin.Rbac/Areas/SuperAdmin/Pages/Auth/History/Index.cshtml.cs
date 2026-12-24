using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.History;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.UI.Pages.Auth.History;

/// <summary>What admins changed in the panel, for super administrators.</summary>
public sealed class IndexModel : SuperAdminPageModel
{
    private readonly ChangeHistoryService _history;

    public IndexModel(ChangeHistoryService history) => _history = history;

    [BindProperty(SupportsGet = true)]
    public ChangeFilter Filter { get; set; } = new();

    // Only from the query: "page" is also the route value that holds the name of the Razor Page, and that one would win.
    [BindProperty(SupportsGet = true)]
    [FromQuery(Name = "page")]
    public int PageNumber { get; set; } = 1;

    public PagedResult<SaChange> Result { get; private set; } = new(Array.Empty<SaChange>(), 0, 1, 30);
    public IReadOnlyList<(string Table, string Title)> Tables { get; private set; } = Array.Empty<(string, string)>();
    public bool IsRecording { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!(await GetActorAsync()).IsSuperAdmin)
        {
            return Forbid(SuperAdminDefaults.Scheme);
        }

        Filter.Page = PageNumber;
        Result = await _history.ListAsync(Filter, HttpContext.RequestAborted);
        Tables = await _history.GetTablesAsync(HttpContext.RequestAborted);
        IsRecording = (await _history.GetStatsAsync(HttpContext.RequestAborted)).IsRecording;
        return Page();
    }

    public string LabelOf(SaChange change) => _history.LabelOf(change);
}

/// <summary>How the pages of the history name and show a change.</summary>
internal static class ChangeText
{
    /// <summary>The kinds of changes, with their names and the colours of their badges.</summary>
    public static readonly IReadOnlyList<(string Action, string Label, string Color)> Kinds = new[]
    {
        (ChangeHistory.Created, "Created", "bg-success"),
        (ChangeHistory.Updated, "Changed", "bg-info text-dark"),
        (ChangeHistory.Deleted, "Deleted", "bg-danger"),
        (ChangeHistory.Relation, "Links changed", "bg-primary"),
        (ChangeHistory.File, "File deleted", "bg-warning text-dark"),
    };

    public static string LabelOf(string action) => Kinds.FirstOrDefault(k => k.Action == action).Label ?? action;

    public static string ColorOf(string action) => Kinds.FirstOrDefault(k => k.Action == action).Color ?? "bg-secondary";

    /// <summary>The links between the panel's own rows: the end of their table, and the names of its two sides.</summary>
    private static readonly (string Table, string Subject, string Title, string Other)[] OwnLinks =
    {
        ("user_roles", "users", "Roles", "Users"),
        ("role_permissions", "roles", "Permissions", "Roles"),
        ("user_permissions", "users", "Permissions", "Users"),
        ("role_menus", "roles", "Menu items", "Roles"),
    };

    /// <summary>The name of the links of a change, without the column that tells its two sides apart.</summary>
    public static string LinksOf(SaChange change)
    {
        var name = (change.Relation ?? "").Split(':')[0];
        var (table, subject, title, other) = OwnLinks.FirstOrDefault(l => name.EndsWith(l.Table, StringComparison.OrdinalIgnoreCase));
        return table is null ? name : change.SubjectType.EndsWith(subject, StringComparison.OrdinalIgnoreCase) ? title : other;
    }

    /// <summary>What changed, for the list. The values of a new or deleted row are all of them, so they are not listed.</summary>
    public static string FieldsOf(SaChange change) => change.Action switch
    {
        ChangeHistory.Updated => string.Join(", ", HistoryValues.Object(change.NewValues).Select(v => v.Key).Order(StringComparer.Ordinal)),
        ChangeHistory.Relation => LinksOf(change),
        ChangeHistory.File => HistoryValues.Text(HistoryValues.Object(change.OldValues)["path"]),
        _ => "",
    };
}
