using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.History;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.UI.Pages.Auth.History;

/// <summary>One change with the values before and after, and its rollback. For super administrators.</summary>
public sealed class DetailsModel : SuperAdminPageModel
{
    private readonly ChangeHistoryService _history;

    public DetailsModel(ChangeHistoryService history) => _history = history;

    public SaChange Change { get; private set; } = new();
    public string? RecordUrl { get; private set; }
    public IReadOnlyList<(string Field, string Before, string After)> Rows { get; private set; } = Array.Empty<(string, string, string)>();

    /// <summary>Every change of the same request.</summary>
    public IReadOnlyList<SaChange> Together { get; private set; } = Array.Empty<SaChange>();

    /// <summary>Values that changed again later, when a rollback found some.</summary>
    public IReadOnlyList<ChangeConflict> Conflicts { get; private set; } = Array.Empty<ChangeConflict>();

    /// <summary>What the rollback that found the conflicts would undo: <c>entry</c> or <c>batch</c>.</summary>
    public string Scope { get; private set; } = "";

    public async Task<IActionResult> OnGetAsync(long id)
    {
        if (!(await GetActorAsync()).IsSuperAdmin)
        {
            return Forbid(SuperAdminDefaults.Scheme);
        }

        return await LoadAsync(id) ? Page() : NotFound();
    }

    public async Task<IActionResult> OnPostAsync(long id, string scope, bool confirmed)
    {
        var actor = await GetActorAsync();
        if (!actor.IsSuperAdmin)
        {
            return Forbid(SuperAdminDefaults.Scheme);
        }

        if (scope is not ("entry" or "batch"))
        {
            return BadRequest();
        }

        try
        {
            var result = await _history.RollBackAsync(actor, id, wholeRequest: scope == "batch", confirmed, HttpContext.RequestAborted);
            if (result.Done)
            {
                FlashSuccess(string.Join(" ", result.Notes.Prepend("Rolled back.")));
                return RedirectToPage(new { id });
            }

            (Conflicts, Scope) = (result.Conflicts, scope);
            return await LoadAsync(id) ? Page() : NotFound();
        }
        catch (SuperAdminValidationException ex)
        {
            FlashError(ex.Message);
            return RedirectToPage(new { id });
        }
    }

    public string LabelOf(SaChange change) =>
        change.Action == ChangeHistory.File ? ChangeText.FieldsOf(change) : _history.LabelOf(change);

    private async Task<bool> LoadAsync(long id)
    {
        var ct = HttpContext.RequestAborted;
        if (await _history.GetAsync(id, ct) is not { } change)
        {
            return false;
        }

        Change = change;
        RecordUrl = _history.UrlOf(change);
        Together = await _history.GetRequestAsync(change.Batch, ct);
        Rows = await RowsAsync(change, ct);
        return true;
    }

    private async Task<IReadOnlyList<(string, string, string)>> RowsAsync(SaChange change, CancellationToken ct)
    {
        const string none = "—";
        if (change.Action == ChangeHistory.File)
        {
            return new[] { (change.Relation ?? "file", ChangeText.FieldsOf(change), none) };
        }

        if (change.Action == ChangeHistory.Relation)
        {
            var names = await _history.GetLinkNamesAsync(change, ct);
            string List(string? keys) => HistoryValues.Keys(keys) is { Count: > 0 } list
                ? string.Join(", ", list.Select(k => names.TryGetValue(k, out var name) ? $"{name} (#{k})" : "#" + k))
                : none;
            return new[]
            {
                (ChangeText.LinksOf(change) + ": removed", List(change.OldValues), none),
                (ChangeText.LinksOf(change) + ": added", none, List(change.NewValues)),
            }.Where(r => r.Item2 != r.Item3).ToList();
        }

        var (before, after) = (HistoryValues.Object(change.OldValues), HistoryValues.Object(change.NewValues));
        return before.Concat(after).Select(v => v.Key).Distinct().Order(StringComparer.Ordinal)
            .Select(name => (name, Text(before, name), Text(after, name))).ToList();

        static string Text(System.Text.Json.Nodes.JsonObject values, string name) => values[name] is { } value ? HistoryValues.Text(value) : none;
    }
}
