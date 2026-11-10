using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Logs;

public sealed class IndexModel : SuperAdminPageModel
{
    private readonly SuperAdminQueries _queries;

    public IndexModel(SuperAdminQueries queries) => _queries = queries;

    [BindProperty(SupportsGet = true)]
    public LogFilter Filter { get; set; } = new();

    [BindProperty(SupportsGet = true, Name = "page")]
    public int PageNumber { get; set; } = 1;

    public PagedResult<SaOperationLog> Result { get; private set; } = new(Array.Empty<SaOperationLog>(), 0, 1, 30);

    public async Task OnGetAsync()
    {
        Filter.Page = PageNumber;
        Result = await _queries.ListLogsAsync(Filter, HttpContext.RequestAborted);
    }

    public async Task<IActionResult> OnPostPurgeAsync(int days)
    {
        var deleted = await _queries.PurgeLogsAsync(days, HttpContext.RequestAborted);
        FlashSuccess($"{deleted} log entries deleted.");
        return RedirectToPage();
    }
}
