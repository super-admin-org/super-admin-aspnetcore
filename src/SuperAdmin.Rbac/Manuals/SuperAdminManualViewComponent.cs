using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Authorization;

namespace SuperAdmin.Rbac.Manuals;

/// <summary>
/// The user manual of the current page: <c>@await Component.InvokeAsync("SuperAdminManual")</c>. The admin layout has it already.
/// Override the markup with <c>/Views/Shared/Components/SuperAdminManual/Default.cshtml</c> in your app.
/// </summary>
[ViewComponent(Name = "SuperAdminManual")]
public sealed class SuperAdminManualViewComponent : ViewComponent
{
    private readonly ICurrentAdmin _admin;
    private readonly IPageManuals _manuals;

    public SuperAdminManualViewComponent(ICurrentAdmin admin, IPageManuals manuals)
    {
        _admin = admin;
        _manuals = manuals;
    }

    public async Task<IViewComponentResult> InvokeAsync()
    {
        var ct = HttpContext.RequestAborted;
        var manual = await _manuals.FindAsync(HttpContext.Request.Path.Value ?? "/", await _admin.GetAsync(ct), ct);
        return manual is null ? Content("") : View(manual);
    }
}
