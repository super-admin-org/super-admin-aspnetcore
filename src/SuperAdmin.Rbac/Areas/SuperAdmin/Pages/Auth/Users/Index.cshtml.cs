using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Users;

public sealed class IndexModel : SuperAdminPageModel
{
    private readonly UserAdminService _users;

    public IndexModel(UserAdminService users) => _users = users;

    [BindProperty(SupportsGet = true, Name = "q")]
    public string? Q { get; set; }

    // Only from the query: "page" is also the route value that holds the name of the Razor Page, and that one would win.
    [BindProperty(SupportsGet = true)]
    [FromQuery(Name = "page")]
    public int PageNumber { get; set; } = 1;

    public PagedResult<SaUser> Result { get; private set; } = new(Array.Empty<SaUser>(), 0, 1, 20);

    public async Task OnGetAsync() => Result = await _users.ListAsync(Q, PageNumber, 20, HttpContext.RequestAborted);

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        try
        {
            await _users.DeleteAsync(await GetActorAsync(), id, HttpContext.RequestAborted);
            FlashSuccess("User deleted.");
        }
        catch (SuperAdminValidationException ex)
        {
            FlashError(ex.Message);
        }

        return RedirectToPage();
    }
}
