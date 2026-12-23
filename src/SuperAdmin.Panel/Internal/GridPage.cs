using System.Globalization;

namespace SuperAdmin.Panel.Internal;

/// <summary>Everything that the view of a list shows. All URLs hold the application's base path.</summary>
internal sealed class GridPage
{
    public required string Title { get; init; }

    public required string ListUrl { get; init; }

    /// <summary>The base of the URLs that change something, such as <c>/admin/posts</c>.</summary>
    public required string ActionUrl { get; init; }

    public required ListState State { get; init; }

    public required string TokenName { get; init; }

    public required string Token { get; init; }

    public string? HeaderHtml { get; init; }

    public string? FooterHtml { get; init; }

    public required IReadOnlyList<HeadingView> Columns { get; init; }

    public required IReadOnlyList<RowView> Rows { get; init; }

    /// <summary>The sums below the list by column, or null without any.</summary>
    public IReadOnlyList<string?>? Totals { get; init; }

    public required IReadOnlyList<FilterView> Filters { get; init; }

    public required IReadOnlyList<(string Label, string Url, bool IsActive)> Tabs { get; init; }

    public required IReadOnlyList<(string Key, string Title, bool IsShown)> ColumnMenu { get; init; }

    public required IReadOnlyList<ActionView> Actions { get; init; }

    public required int Total { get; init; }

    public required int Page { get; init; }

    public required int Pages { get; init; }

    public required int Size { get; init; }

    public required IReadOnlyList<int> Sizes { get; init; }

    public required bool HasPages { get; init; }

    public required bool HasSearch { get; init; }

    public string? SearchHint { get; init; }

    public string? CreateUrl { get; init; }

    public string? ExportUrl { get; init; }

    public required bool CanDelete { get; init; }

    /// <summary>The rows have handles: the list is in the saved order, and the admin may change it.</summary>
    public required bool CanOrder { get; init; }

    /// <summary>The list could be dragged into order, if it were not sorted by a column.</summary>
    public string? OrderUrl { get; init; }

    public required bool HasFixedHeader { get; init; }

    public required (int First, int Last) FixedColumns { get; init; }

    public required bool OpensOnDoubleClick { get; init; }

    public required bool HasHotKeys { get; init; }

    /// <summary>The choices of the columns that the admin can change, by column, as JSON.</summary>
    public required string OptionsJson { get; init; }

    public IEnumerable<(string Url, string Icon, string Label)> Exports()
    {
        foreach (var (format, name, icon) in new[] { ("csv", "CSV", "icon-file-csv"), ("xlsx", "Excel", "icon-file-excel") })
        {
            yield return (State.UrlOf(ActionUrl + "/export", ("format", format)), icon, "All rows as " + name);
            if (Pages > 1)
            {
                yield return (State.UrlOf(ActionUrl + "/export", ("format", format), (ListState.Page, Page.ToString(CultureInfo.InvariantCulture))), icon, "This page as " + name);
            }
        }
    }

    public IEnumerable<ActionView> ActionsFor(ActionFor scope) => Actions.Where(a => a.Scope == scope);

    public bool HasSelection => CanDelete || ExportUrl is not null || Actions.Any(a => a.Scope == ActionFor.Batch);

    public bool HasRowButtons => CanDelete || Actions.Any(a => a.Scope == ActionFor.Row) || Rows.Any(r => r.EditUrl is not null || r.ShowUrl is not null);

    public int Span => Columns.Count + (HasSelection ? 1 : 0) + (CanOrder ? 1 : 0) + (HasRowButtons ? 1 : 0);

    public IEnumerable<FilterView> PanelFilters => Filters.Where(f => !f.IsHidden && !f.IsSelector && f.Heading is null);

    public bool IsNarrowed => State.Get(ListState.Search).Length > 0 || Filters.Any(f => f.IsFilled);
}

internal sealed record HeadingView(string Key, string Title, string? Help, string? SortUrl, string? Sorted, bool IsNumber, FilterView? Filter);

internal sealed record RowView(string Key, IReadOnlyList<string> Cells, string? EditUrl, string? ShowUrl, IReadOnlySet<string> Actions);

internal sealed record ActionView(
    string Key,
    string Title,
    ActionFor Scope,
    string? Icon,
    bool IsDanger,
    string? Question,
    IReadOnlyList<ActionFieldView> Fields);

internal sealed record ActionFieldView(ActionField Field, string Value, IReadOnlyList<ChoiceView>? Choices);

internal sealed record ChoiceView(string Value, string Label, bool IsSelected);

/// <summary>A filter with what the URL holds for it.</summary>
internal sealed class FilterView
{
    public required string Name { get; init; }

    public required string Label { get; init; }

    /// <summary>text, select, checkboxes, range or group.</summary>
    public required string Input { get; init; }

    public string Type { get; init; } = "text";

    public string? Step { get; init; }

    public string? Min { get; init; }

    public string? Max { get; init; }

    public string Value { get; init; } = "";

    public string From { get; init; } = "";

    public string To { get; init; } = "";

    public string? Help { get; init; }

    public string? Problem { get; set; }

    public bool IsHidden { get; init; }

    public bool IsSelector { get; init; }

    public string? Heading { get; init; }

    public IReadOnlyList<ChoiceView>? Choices { get; init; }

    /// <summary>The comparisons of a group filter.</summary>
    public IReadOnlyList<ChoiceView>? Operators { get; init; }

    public bool IsFilled => Input switch
    {
        "checkboxes" => Choices!.Any(c => c.IsSelected),
        "range" => From.Length > 0 || To.Length > 0,
        _ => Value.Length > 0,
    };
}
