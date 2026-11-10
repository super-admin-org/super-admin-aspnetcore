using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Users;

public sealed class EditModel : SuperAdminPageModel
{
    private readonly UserAdminService _users;
    private readonly RoleAdminService _roles;
    private readonly SuperAdminQueries _queries;

    public EditModel(UserAdminService users, RoleAdminService roles, SuperAdminQueries queries)
    {
        _users = users;
        _roles = roles;
        _queries = queries;
    }

    [BindProperty]
    public UserInput Input { get; set; } = new();

    [BindProperty]
    public string? PasswordConfirm { get; set; }

    public int? Id { get; private set; }
    public IReadOnlyList<SaRole> AllRoles { get; private set; } = Array.Empty<SaRole>();
    public IReadOnlyList<SaPermission> AllPermissions { get; private set; } = Array.Empty<SaPermission>();

    public async Task<IActionResult> OnGetAsync(int? id)
    {
        Id = id;
        if (id is int userId)
        {
            var user = await _users.GetAsync(userId, HttpContext.RequestAborted);
            if (user is null)
            {
                return NotFound();
            }

            Input = new UserInput
            {
                UserName = user.UserName,
                DisplayName = user.DisplayName,
                Email = user.Email,
                AvatarUrl = user.AvatarUrl,
                IsActive = user.IsActive,
                MustChangePassword = user.MustChangePassword,
                RoleIds = user.Roles.Select(r => r.RoleId).ToList(),
                PermissionIds = user.Permissions.Select(p => p.PermissionId).ToList(),
            };
        }

        await LoadListsAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int? id)
    {
        Id = id;
        if (!string.IsNullOrEmpty(Input.Password) && Input.Password != PasswordConfirm)
        {
            ModelState.AddModelError(string.Empty, "The password and its confirmation do not match.");
        }

        if (ModelState.IsValid)
        {
            try
            {
                var actor = await GetActorAsync();
                if (id is int userId)
                {
                    await _users.UpdateAsync(actor, userId, Input, HttpContext.RequestAborted);
                }
                else
                {
                    await _users.CreateAsync(actor, Input, HttpContext.RequestAborted);
                }

                FlashSuccess("User saved.");
                return RedirectToPage("/Auth/Users/Index", new { area = SuperAdminDefaults.Area });
            }
            catch (SuperAdminValidationException ex)
            {
                ModelState.AddModelError(string.Empty, ex.Message);
            }
        }

        await LoadListsAsync();
        return Page();
    }

    private async Task LoadListsAsync()
    {
        AllRoles = await _roles.AllAsync(HttpContext.RequestAborted);
        AllPermissions = await _queries.AllPermissionsAsync(HttpContext.RequestAborted);
    }
}
