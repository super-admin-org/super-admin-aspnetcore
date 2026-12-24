using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Management;
using SuperAdmin.Rbac.Menu;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Users;

public sealed class DetailsModel : SuperAdminPageModel
{
    private readonly UserAdminService _users;
    private readonly RoleAdminService _roles;
    private readonly IAccessService _access;
    private readonly IMenuService _menu;
    private readonly SuperAdminQueries _queries;

    public DetailsModel(UserAdminService users, RoleAdminService roles, IAccessService access, IMenuService menu, SuperAdminQueries queries)
    {
        _users = users;
        _roles = roles;
        _access = access;
        _menu = menu;
        _queries = queries;
    }

    public SaUser? Account { get; private set; }
    public AccessSnapshot? Snapshot { get; private set; }
    public IReadOnlyList<MenuNode> VisibleMenu { get; private set; } = Array.Empty<MenuNode>();
    public IReadOnlyList<(string Slug, string Name, string Source)> EffectivePermissions { get; private set; } = Array.Empty<(string, string, string)>();

    [BindProperty(SupportsGet = true, Name = "path")]
    public string? TestPath { get; set; }

    [BindProperty(SupportsGet = true, Name = "method")]
    public string TestMethod { get; set; } = "GET";

    public bool? TestResult { get; private set; }

    /// <summary>Whether the user hierarchy lets this admin change the user.</summary>
    public bool CanManage { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var ct = HttpContext.RequestAborted;
        Account = await _users.GetAsync(id, ct);
        if (Account is null)
        {
            return NotFound();
        }

        var rules = await _users.RulesForAsync(await GetActorAsync(), ct);
        if (rules.Manageable()?.Contains(id) == false)
        {
            return Forbid(SuperAdminDefaults.Scheme);
        }

        CanManage = rules.CanManage(Account);
        Snapshot = await _access.GetSnapshotAsync(id, ct);
        if (Snapshot is not null)
        {
            VisibleMenu = await _menu.GetVisibleTreeAsync(Snapshot, ct);
            if (!string.IsNullOrWhiteSpace(TestPath))
            {
                TestMethod = RouteRuleParser.AllowedMethods.Contains(TestMethod?.ToUpperInvariant()) ? TestMethod!.ToUpperInvariant() : "GET";
                TestResult = await _access.CanAccessUrlAsync(Snapshot, TestMethod, TestPath, ct);
            }
        }

        // Explain where each permission comes from.
        var all = (await _queries.AllPermissionsAsync(ct)).ToDictionary(p => p.Id);
        var sources = new Dictionary<int, List<string>>();
        foreach (var direct in Account.Permissions)
        {
            Add(sources, direct.PermissionId, "direct");
        }

        foreach (var userRole in Account.Roles)
        {
            var role = await _roles.GetAsync(userRole.RoleId, ct);
            foreach (var rp in role?.Permissions ?? new List<SaRolePermission>())
            {
                Add(sources, rp.PermissionId, "role " + userRole.Role!.Name);
            }
        }

        var byName = all.Values.ToLookup(p => p.Name, p => p.Id);
        foreach (var (permission, from) in await _users.InheritedPermissionsAsync(Account, ct))
        {
            foreach (var permissionId in byName[permission])
            {
                Add(sources, permissionId, "users below: " + string.Join(", ", from));
            }
        }

        EffectivePermissions = sources
            .Where(s => all.ContainsKey(s.Key))
            .Select(s => (all[s.Key].Slug, all[s.Key].Name, string.Join(", ", s.Value)))
            .OrderBy(x => x.Slug, StringComparer.Ordinal)
            .ToList();

        return Page();
    }

    public async Task<IActionResult> OnPostUnlockAsync(int id)
    {
        try
        {
            await _users.UnlockAsync(await GetActorAsync(), id, HttpContext.RequestAborted);
            FlashSuccess("User unlocked.");
        }
        catch (SuperAdminValidationException ex)
        {
            FlashError(ex.Message);
        }

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostForceLogoutAsync(int id)
    {
        try
        {
            await _users.ForceLogoutAsync(await GetActorAsync(), id, HttpContext.RequestAborted);
            FlashSuccess("User signed out of every session.");
        }
        catch (SuperAdminValidationException ex)
        {
            FlashError(ex.Message);
        }

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostResetTwoFactorAsync(int id)
    {
        try
        {
            await _users.ResetTwoFactorAsync(await GetActorAsync(), id, HttpContext.RequestAborted);
            FlashSuccess("Two-factor sign-in is off for this user, and they were signed out. They can set it up again after signing in.");
        }
        catch (SuperAdminValidationException ex)
        {
            FlashError(ex.Message);
        }

        return RedirectToPage(new { id });
    }

    private static void Add(Dictionary<int, List<string>> map, int id, string source)
    {
        if (!map.TryGetValue(id, out var list))
        {
            map[id] = list = new List<string>();
        }

        list.Add(source);
    }
}
