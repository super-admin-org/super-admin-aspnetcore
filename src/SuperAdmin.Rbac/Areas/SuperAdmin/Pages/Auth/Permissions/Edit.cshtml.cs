using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Permissions;

public sealed class EditModel : SuperAdminPageModel
{
    private readonly PermissionAdminService _permissions;

    public EditModel(PermissionAdminService permissions) => _permissions = permissions;

    [BindProperty]
    public string Name { get; set; } = "";

    [BindProperty]
    public string Slug { get; set; } = "";

    [BindProperty]
    public string? GroupName { get; set; }

    [BindProperty]
    public string? Description { get; set; }

    [BindProperty]
    public string? RoutesText { get; set; }

    public int? Id { get; private set; }
    public bool IsSystem { get; private set; }
    public IReadOnlyList<string> Groups { get; private set; } = Array.Empty<string>();

    /// <summary>Prefill from the Routes page: <c>?pattern=/admin/posts&amp;methods=GET&amp;slug=posts.list</c>.</summary>
    public async Task<IActionResult> OnGetAsync(int? id, string? pattern, string? methods, string? slug, string? name, string? group)
    {
        Id = id;
        if (id is int permissionId)
        {
            var permission = await _permissions.GetAsync(permissionId, HttpContext.RequestAborted);
            if (permission is null)
            {
                return NotFound();
            }

            IsSystem = permission.IsSystem;
            Name = permission.Name;
            Slug = permission.Slug;
            GroupName = permission.GroupName;
            Description = permission.Description;
            RoutesText = string.Join("\n", permission.Routes.OrderBy(r => r.SortOrder).Select(r => RouteRuleParser.Format(r.HttpMethods, r.PathPattern)));
        }
        else
        {
            Slug = slug ?? "";
            Name = name ?? "";
            GroupName = group;
            if (!string.IsNullOrWhiteSpace(pattern))
            {
                RoutesText = RouteRuleParser.Format(methods == "ANY" ? "" : methods ?? "", pattern);
            }
        }

        Groups = await _permissions.GroupsAsync(HttpContext.RequestAborted);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int? id)
    {
        Id = id;
        var rules = RouteRuleParser.ParseLines(RoutesText, out var errors);
        foreach (var error in errors)
        {
            ModelState.AddModelError(string.Empty, error);
        }

        if (ModelState.IsValid)
        {
            var input = new PermissionInput
            {
                Name = Name,
                Slug = Slug,
                GroupName = GroupName,
                Description = Description,
                Routes = rules.Select(r => new RouteInput { Methods = r.Methods, Pattern = r.Pattern }).ToList(),
            };

            try
            {
                var actor = await GetActorAsync();
                if (id is int permissionId)
                {
                    await _permissions.UpdateAsync(actor, permissionId, input, HttpContext.RequestAborted);
                }
                else
                {
                    await _permissions.CreateAsync(actor, input, HttpContext.RequestAborted);
                }

                FlashSuccess("Permission saved.");
                return RedirectToPage("/Auth/Permissions/Index", new { area = SuperAdminDefaults.Area });
            }
            catch (SuperAdminValidationException ex)
            {
                ModelState.AddModelError(string.Empty, ex.Message);
            }
        }

        if (id is int existing)
        {
            IsSystem = (await _permissions.GetAsync(existing, HttpContext.RequestAborted))?.IsSystem ?? false;
        }

        Groups = await _permissions.GroupsAsync(HttpContext.RequestAborted);
        return Page();
    }
}
