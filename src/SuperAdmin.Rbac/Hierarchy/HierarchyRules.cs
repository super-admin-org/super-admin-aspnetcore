using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.Hierarchy;

/// <summary>What an admin may do with users, roles and permissions while the user hierarchy is on. Super administrators are never limited.</summary>
internal sealed class HierarchyRules
{
    public const int HighestLevel = 1_000_000;
    public const string DeniedUser = "You may not change this user.";
    public const string DeniedRole = "You may only create and change roles below your own level.";
    public const string DeniedPermission = "You may not change a permission that you have yourself.";
    private const string DeniedParent = "You may only place users below yourself.";
    public const string InvalidParent = "This user cannot be the parent: it does not exist or is below this user.";

    private readonly AccessSnapshot _actor;
    private readonly HierarchySettings _settings;

    private HierarchyRules(AccessSnapshot actor, HierarchySettings settings, UserTree tree)
    {
        _actor = actor;
        _settings = settings;
        Tree = tree;
        Root = tree.Root(settings.TopUserId);
    }

    public UserTree Tree { get; }

    /// <summary>The user at the top, or null without users.</summary>
    public int? Root { get; }

    public bool Enabled => _settings.Enabled;

    /// <summary>True when the levels and the tree limit this admin.</summary>
    public bool Restricts => _settings.Enabled && !_actor.IsSuperAdmin;

    public static async Task<HierarchyRules> LoadAsync(SuperAdminDbContext db, AccessSnapshot actor, HierarchySettings settings, CancellationToken ct) =>
        new(actor, settings, await UserTree.LoadAsync(db, ct));

    /// <summary>The rank of a user: the highest level of their own roles, which must be loaded.</summary>
    public static int LevelOf(SaUser user) =>
        user.Roles.Any(r => r.Role!.IsSuperAdmin) ? int.MaxValue : user.Roles.Select(r => r.Role!.Level).DefaultIfEmpty(0).Max();

    /// <summary>The users that this admin manages, or null for all of them.</summary>
    public IReadOnlyList<int>? Manageable() =>
        Restricts && (_actor.LimitUsers ?? _settings.LimitUsers) ? Tree.Below(_actor.UserId).Prepend(_actor.UserId).ToList() : null;

    /// <summary>Whether this admin may change or delete the user, whose roles must be loaded.</summary>
    public bool CanManage(SaUser user) =>
        !Restricts || user.Id == _actor.UserId || (LevelOf(user) <= _actor.Level && Manageable()?.Contains(user.Id) != false);

    public bool CanManageRole(SaRole role) => CanManageRole(role.IsSuperAdmin, role.Level);

    public bool CanManageRole(bool isSuperAdmin, int level) => !Restricts || (!isSuperAdmin && level < _actor.Level);

    public bool MayGiveRole(SaRole role) => CanManageRole(role) || _actor.RoleIds.Contains(role.Id);

    public bool MayGivePermission(int id) => !Restricts || _actor.HasWildcard || _actor.PermissionIds.Contains(id);

    public bool CanChangePermission(int id) => !Restricts || !MayGivePermission(id);

    /// <summary>The users that can be above this one, or above a new one when <paramref name="id"/> is null.</summary>
    public IReadOnlyList<int> PossibleParents(int? id)
    {
        IEnumerable<int> parents = Restricts ? Tree.Below(_actor.UserId).Prepend(_actor.UserId) : Tree.Ids;
        return id is int user ? parents.Except(Tree.Below(user).Append(user)).ToList() : parents.ToList();
    }

    /// <summary>
    /// Whether this admin may choose the parent of the user, or of a new one when <paramref name="id"/> is null.
    /// Who isn't a super administrator moves only the users below, because a parent gains the permissions of its children.
    /// </summary>
    public bool CanMove(int? id) => id is not int user || (user != Root && (!Restricts || Tree.Below(_actor.UserId).Contains(user)));

    /// <summary>The parent of a new user that names none.</summary>
    public int? UsualParent => Restricts ? _actor.UserId : Root;

    /// <summary>The parent to store after checking the one that was asked for. <paramref name="user"/> is null for a new user.</summary>
    public int? ParentFor(SaUser? user, int? asked)
    {
        if (asked is not > 0)
        {
            return user is null ? UsualParent : user.ParentId;
        }

        if (user is not null && (user.Id == Root || asked == user.ParentId))
        {
            return user.ParentId;
        }

        if (!Tree.Has(asked.Value) || (user is not null && (asked == user.Id || Tree.Below(user.Id).Contains(asked.Value))))
        {
            throw new SuperAdminValidationException(InvalidParent);
        }

        return CanMove(user?.Id) && PossibleParents(user?.Id).Contains(asked.Value)
            ? asked
            : throw new SuperAdminValidationException(DeniedParent);
    }

    /// <summary>The roles to save for a user: the chosen ones, and those that this admin may not take away.</summary>
    public List<int> RolesFor(SaUser? user, IReadOnlyCollection<int> chosen, IReadOnlyCollection<SaRole> roles)
    {
        var self = user is not null && user.Id == _actor.UserId;
        var givable = roles.Where(r => !self && MayGiveRole(r)).Select(r => r.Id).ToHashSet();
        return Keep(
            chosen, user?.Roles.Select(r => r.RoleId), givable.Contains,
            "You may only give roles below your level, or roles you have yourself.");
    }

    /// <summary>The same as <see cref="RolesFor"/> for permissions. <paramref name="self"/>: the admin changes their own account.</summary>
    public List<int> PermissionsFor(IReadOnlyCollection<int> chosen, IEnumerable<int>? current, bool self) =>
        Keep(chosen, current, id => !self && MayGivePermission(id), "You may only give permissions you have yourself.");

    public bool IsSelf(SaUser user) => user.Id == _actor.UserId;

    private List<int> Keep(IReadOnlyCollection<int> chosen, IEnumerable<int>? current, Func<int, bool> mayGive, string denied)
    {
        if (!Restricts)
        {
            return chosen.ToList();
        }

        var existing = current?.ToHashSet() ?? new HashSet<int>();
        if (chosen.Any(id => !mayGive(id) && !existing.Contains(id)))
        {
            throw new SuperAdminValidationException(denied);
        }

        return chosen.Concat(existing.Where(id => !mayGive(id))).Distinct().ToList();
    }
}
