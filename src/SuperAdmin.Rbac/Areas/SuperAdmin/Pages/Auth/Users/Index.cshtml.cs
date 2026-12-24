using Microsoft.AspNetCore.Mvc;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Hierarchy;
using SuperAdmin.Rbac.Management;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.UI.Pages.Auth.Users;

public sealed class IndexModel : SuperAdminPageModel
{
    private const int MostInTree = 500;

    private readonly UserAdminService _users;
    private readonly SuperAdminQueries _queries;
    private readonly IPanelSettings _settings;
    private AccessSnapshot _actor = AccessSnapshot.System;
    private HierarchyRules? _rules;

    public IndexModel(UserAdminService users, SuperAdminQueries queries, IPanelSettings settings)
    {
        _users = users;
        _queries = queries;
        _settings = settings;
    }

    [BindProperty(SupportsGet = true, Name = "q")]
    public string? Q { get; set; }

    // Only from the query: "page" is also the route value that holds the name of the Razor Page, and that one would win.
    [BindProperty(SupportsGet = true)]
    [FromQuery(Name = "page")]
    public int PageNumber { get; set; } = 1;

    public PagedResult<SaUser> Result { get; private set; } = new(Array.Empty<SaUser>(), 0, 1, 20);

    /// <summary>Whether the user hierarchy is on.</summary>
    public bool HasHierarchy => _rules!.Enabled;

    public bool CanSetHierarchy => _actor.IsSuperAdmin;

    /// <summary>The panel of the hierarchy stays open after its form was sent.</summary>
    public bool HierarchyIsOpen { get; private set; }

    /// <summary>The names of the users above the listed ones.</summary>
    public IReadOnlyDictionary<int, string> Names { get; private set; } = new Dictionary<int, string>();

    /// <summary>Every user in the order of the tree. Null when there are too many.</summary>
    public IReadOnlyList<(int Id, string Name, int Depth)>? Tree { get; private set; }

    public IReadOnlyList<(string Name, string Label, string Help, bool IsOn)> Switches { get; private set; } = Array.Empty<(string, string, string, bool)>();

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        _actor = await GetActorAsync();
        _rules = await _users.RulesForAsync(_actor, ct);
        HierarchyIsOpen = TempData["SuperAdmin.Hierarchy"] is not null;
        Result = await _users.ListAsync(_actor, Q, PageNumber, 20, ct);
        if (HasHierarchy)
        {
            Names = await _queries.UserNamesAsync(Result.Items.Select(u => u.ParentId).OfType<int>().Distinct().ToList(), ct);
        }

        if (!CanSetHierarchy)
        {
            return;
        }

        var hierarchy = (await _settings.GetAsync(ct)).Hierarchy;
        Switches = new[]
        {
            (nameof(HierarchyInput.Enabled), "User hierarchy", "Off: the panel ignores the tree, the role levels and the switches below.", hierarchy.Enabled),
            (nameof(HierarchyInput.InheritPermissions), "Inherit permissions", "A parent also has the permissions of the users below. The Administrator role never flows up.", hierarchy.InheritPermissions),
            (nameof(HierarchyInput.InheritRows), "Inherit list rows", "A parent also sees the rows of the users below, on pages whose rows have an owner.", hierarchy.InheritRows),
            (nameof(HierarchyInput.LimitUsers), "Limit users page", "Users who are not administrators manage only themselves and the users below them.", hierarchy.LimitUsers),
        };
        if (_rules.Tree.Ids.Count <= MostInTree)
        {
            var names = await _queries.UserNamesAsync(_rules.Tree.Ids, ct);
            Tree = _rules.Tree.InOrder().Select(u => (u.Id, names.GetValueOrDefault(u.Id) ?? "#" + u.Id, u.Depth)).ToList();
        }
    }

    public bool CanManage(SaUser user) => _rules!.CanManage(user);

    public bool CanDelete(SaUser user) => CanManage(user) && user.Id != _actor.UserId && !(HasHierarchy && user.Id == _rules!.Root);

    public async Task<IActionResult> OnPostHierarchyAsync([Bind(Prefix = "Hierarchy")] HierarchyInput input)
    {
        try
        {
            await _settings.SaveHierarchyAsync(await GetActorAsync(), input, HttpContext.RequestAborted);
            FlashSuccess("Hierarchy settings saved.");
            TempData["SuperAdmin.Hierarchy"] = true;
        }
        catch (SuperAdminValidationException ex)
        {
            FlashError(ex.Message);
        }

        return RedirectToPage();
    }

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
