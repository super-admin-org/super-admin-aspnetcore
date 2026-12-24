namespace SuperAdmin.Rbac;

/// <summary>
/// The user hierarchy: a tree of the admin users with a level for each role. Permissions and rows flow up from a user
/// to the users above, never down. The administrators' switches on the Users page replace these values.
/// </summary>
public sealed class HierarchyOptions
{
    /// <summary>Off: the panel ignores the tree, the role levels and the other switches. A new database starts with it on.</summary>
    public bool Enabled { get; set; }

    /// <summary>A parent also has the permissions of the users below. Super administrator roles never flow up.</summary>
    public bool InheritPermissions { get; set; } = true;

    /// <summary>A parent also sees the rows of the users below, on pages whose rows have an owner.</summary>
    public bool InheritRows { get; set; } = true;

    /// <summary>Users who are not super administrators manage only themselves and the users below them.</summary>
    public bool LimitUsers { get; set; } = true;

    /// <summary>The user at the top of the tree. When it does not exist or has a parent, the first user without a parent is at the top.</summary>
    public int TopUserId { get; set; } = 1;
}

/// <summary>The switches of the user hierarchy that apply now: the administrators' choices on top of <see cref="HierarchyOptions"/>.</summary>
public sealed record HierarchySettings(bool Enabled, bool InheritPermissions, bool InheritRows, bool LimitUsers, int TopUserId)
{
    internal const string EnabledKey = "panel.hierarchy";
    internal const string PermissionsKey = "panel.hierarchy_permissions";
    internal const string RowsKey = "panel.hierarchy_rows";
    internal const string UsersKey = "panel.hierarchy_users";

    internal static HierarchySettings From(IReadOnlyDictionary<string, string> rows, HierarchyOptions options) => new(
        Read(rows, EnabledKey) ?? options.Enabled,
        Read(rows, PermissionsKey) ?? options.InheritPermissions,
        Read(rows, RowsKey) ?? options.InheritRows,
        Read(rows, UsersKey) ?? options.LimitUsers,
        options.TopUserId);

    internal static bool? Read(IReadOnlyDictionary<string, string> rows, string key) =>
        rows.GetValueOrDefault(key) switch { "on" => true, "off" => false, _ => null };

    internal static string? Write(bool? value) => value switch { true => "on", false => "off", null => null };
}

/// <summary>New values for the switches of the user hierarchy. Null keeps the current value.</summary>
public sealed class HierarchyInput
{
    public bool? Enabled { get; set; }
    public bool? InheritPermissions { get; set; }
    public bool? InheritRows { get; set; }
    public bool? LimitUsers { get; set; }
}
