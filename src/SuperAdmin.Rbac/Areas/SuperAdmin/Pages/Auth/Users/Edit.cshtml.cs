using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Hierarchy;
using SuperAdmin.Rbac.Management;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Users;

public sealed class EditModel : SuperAdminPageModel
{
    private readonly UserAdminService _users;
    private readonly RoleAdminService _roles;
    private readonly SuperAdminQueries _queries;
    private readonly IPanelSettings _settings;
    private HierarchyRules? _rules;
    private bool _isSelf;

    public EditModel(UserAdminService users, RoleAdminService roles, SuperAdminQueries queries, IPanelSettings settings)
    {
        _settings = settings;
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

    /// <summary>The users that can be above this one. Null hides the choice.</summary>
    public IReadOnlyList<(int Id, string Name)>? Parents { get; private set; }

    /// <summary>The user's own values of the hierarchy switches, and the panel's. Empty hides them.</summary>
    public IReadOnlyList<(string Name, string Label, bool? Value, bool Usual)> Switches { get; private set; } = Array.Empty<(string, string, bool?, bool)>();

    /// <summary>The permissions that the user has through the users below. Null while the hierarchy is off.</summary>
    public IReadOnlyList<(string Permission, IReadOnlyList<string> From)>? Inherited { get; private set; }

    /// <summary>False for a role that the user keeps, but that this admin may not give or take.</summary>
    public bool MayGive(SaRole role) => !_rules!.Restricts || (!_isSelf && _rules.MayGiveRole(role));

    public bool MayGive(SaPermission permission) => !_rules!.Restricts || (!_isSelf && _rules.MayGivePermission(permission.Id));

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

            if (!(await _users.RulesForAsync(await GetActorAsync(), HttpContext.RequestAborted)).CanManage(user))
            {
                return Forbid(SuperAdminDefaults.Scheme);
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
                ParentId = user.ParentId,
                Switches = new UserSwitches { InheritPermissions = user.InheritPermissions, InheritRows = user.InheritRows, LimitUsers = user.LimitUsers },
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
        var ct = HttpContext.RequestAborted;
        var actor = await GetActorAsync();
        var user = Id is int id ? await _users.GetAsync(id, ct) : null;
        _rules = await _users.RulesForAsync(actor, ct);
        _isSelf = user is not null && _rules.IsSelf(user);
        AllRoles = (await _roles.AllAsync(ct)).Where(r => MayGive(r) || user?.Roles.Any(x => x.RoleId == r.Id) == true).ToList();
        AllPermissions = (await _queries.AllPermissionsAsync(ct)).Where(p => MayGive(p) || user?.Permissions.Any(x => x.PermissionId == p.Id) == true).ToList();
        if (!_rules.Enabled)
        {
            return;
        }

        if (_rules.CanMove(Id))
        {
            var names = await _queries.UserNamesAsync(_rules.PossibleParents(Id), ct);
            Input.ParentId ??= Id is null ? _rules.UsualParent : null;
            Parents = names.Select(n => (n.Key, n.Value)).OrderBy(n => n.Value, StringComparer.OrdinalIgnoreCase).ToList();
        }

        if (actor.IsSuperAdmin)
        {
            var usual = (await _settings.GetAsync(ct)).Hierarchy;
            Switches = new[]
            {
                (nameof(UserSwitches.InheritPermissions), "Inherit permissions", Input.Switches?.InheritPermissions, usual.InheritPermissions),
                (nameof(UserSwitches.InheritRows), "Inherit list rows", Input.Switches?.InheritRows, usual.InheritRows),
                (nameof(UserSwitches.LimitUsers), "Limit users page", Input.Switches?.LimitUsers, usual.LimitUsers),
            };
        }

        Inherited = user is null ? null : await _users.InheritedPermissionsAsync(user, ct);
    }
}
