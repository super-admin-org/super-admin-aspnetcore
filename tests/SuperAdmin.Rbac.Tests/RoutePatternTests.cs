using System.Collections.Frozen;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Menu;

namespace SuperAdmin.Rbac.Tests;

public class RoutePatternTests
{
    [Theory]
    [InlineData("/admin/posts", "", "GET", "/admin/posts", true)]
    [InlineData("/admin/posts", "", "GET", "/admin/posts/", true)]          // trailing slash
    [InlineData("/admin/posts", "", "GET", "/Admin/POSTS", true)]           // case-insensitive
    [InlineData("/admin/posts", "", "GET", "//admin//posts", true)]         // double slashes collapse
    [InlineData("/admin/posts", "", "GET", "/admin/posts/1", false)]
    [InlineData("/admin/posts", "", "GET", "/admin/post", false)]
    [InlineData("/admin/posts/*", "", "GET", "/admin/posts/1/edit", true)]   // * crosses "/"
    [InlineData("/admin/posts/*", "", "GET", "/admin/posts", false)]         // needs the second rule
    [InlineData("/admin/posts/{id}", "GET", "GET", "/admin/posts/1", true)]
    [InlineData("/admin/posts/{id}", "GET", "GET", "/admin/posts/1/edit", false)]
    [InlineData("/admin/posts/{id}", "GET", "DELETE", "/admin/posts/1", false)]
    [InlineData("/admin/posts/{id}/edit", "GET,POST", "POST", "/admin/posts/7/edit", true)]
    [InlineData("/admin/posts", "GET", "HEAD", "/admin/posts", true)]        // HEAD = GET
    [InlineData("/admin/posts*", "", "GET", "/admin/postsecret", true)]      // documented pitfall
    [InlineData("*", "", "POST", "/anything/at/all", true)]
    [InlineData("/admin", "", "GET", "/admin", true)]
    [InlineData("/admin", "", "GET", "/admin/auth/users", false)]
    [InlineData("/admin/a.b", "", "GET", "/admin/aXb", false)]               // regex chars are literal
    public void Rule_matches_as_documented(string pattern, string methods, string method, string path, bool expected)
    {
        var rule = new CompiledRouteRule(1, "test", methods, pattern);
        Assert.Equal(expected, rule.IsMatch(method, PathNormalizer.Normalize(path)));
    }

    [Theory]
    [InlineData("/admin/{")]
    [InlineData("/admin/{}")]
    [InlineData("/admin/}")]
    [InlineData("   ")]
    public void Invalid_patterns_are_rejected(string pattern)
    {
        Assert.False(RoutePatternCompiler.TryValidate(pattern, out var error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("/admin/posts", "", "/admin/posts")]
    [InlineData("GET /admin/posts", "GET", "/admin/posts")]
    [InlineData("get,post /admin/posts/*", "GET,POST", "/admin/posts/*")]
    [InlineData("GET,POST:/admin/posts", "GET,POST", "/admin/posts")]         // Laravel style
    [InlineData("ANY /admin/posts", "", "/admin/posts")]
    [InlineData("*", "", "*")]
    [InlineData("admin/posts/", "", "/admin/posts")]
    public void Rule_lines_parse(string line, string methods, string pattern)
    {
        Assert.True(RouteRuleParser.TryParse(line, out var rule, out var error), error);
        Assert.Equal(methods, rule!.Methods);
        Assert.Equal(pattern, rule.Pattern);
    }

    [Fact]
    public void Unknown_method_is_rejected()
    {
        Assert.False(RouteRuleParser.TryParse("FETCH /admin", out _, out var error));
        Assert.Contains("FETCH", error);
    }

    [Fact]
    public void Evaluator_grants_only_rules_of_held_permissions()
    {
        var rules = new CompiledRuleSet("v", new[]
        {
            new CompiledRouteRule(1, "posts.list", "GET", "/admin/posts"),
            new CompiledRouteRule(2, "posts.delete", "POST", "/admin/posts/{id}/delete"),
        });
        var editor = Snapshot(permissionIds: new[] { 1 }, slugs: new[] { "posts.list" });

        Assert.True(AccessEvaluator.CanAccessUrl(editor, rules, "GET", "/admin/posts"));
        Assert.False(AccessEvaluator.CanAccessUrl(editor, rules, "POST", "/admin/posts/1/delete"));
        Assert.True(AccessEvaluator.HasPermission(editor, "posts.list"));
        Assert.False(AccessEvaluator.HasPermission(editor, "posts.delete"));
    }

    [Fact]
    public void Super_admin_and_wildcard_pass_everything_but_inactive_users_do_not()
    {
        var rules = new CompiledRuleSet("v", Array.Empty<CompiledRouteRule>());
        Assert.True(AccessEvaluator.CanAccessUrl(Snapshot(superAdmin: true), rules, "DELETE", "/x"));
        Assert.True(AccessEvaluator.HasPermission(Snapshot(wildcard: true), "anything"));
        Assert.False(AccessEvaluator.CanAccessUrl(Snapshot(superAdmin: true, active: false), rules, "GET", "/x"));
    }

    [Fact]
    public void Menu_filter_applies_url_role_permission_and_hides_empty_groups()
    {
        var rules = new CompiledRuleSet("v", new[] { new CompiledRouteRule(1, "posts.list", "GET", "/admin/posts") });
        var tree = MenuNode.BuildTree(new[]
        {
            Node(1, null, "Content", url: null),
            Node(2, 1, "Posts", "/admin/posts"),
            Node(3, 1, "Users", "/admin/auth/users"),
            Node(4, null, "Admin", url: null),
            Node(5, 4, "Roles", "/admin/auth/roles"),
            Node(6, null, "Docs", "https://example.com"),
            Node(7, null, "Editors only", "https://example.com/e", roles: new[] { 99 }),
            Node(8, null, "Needs perm", "https://example.com/p", permissionId: 2),
            Node(9, null, "Hidden", "/admin/posts", active: false),
        });
        var user = Snapshot(permissionIds: new[] { 1 }, slugs: new[] { "posts.list" });

        var visible = MenuNode.Flatten(MenuService.Filter(tree, user, rules)).Select(x => x.Node.Title).ToList();

        Assert.Equal(new[] { "Content", "Posts", "Docs" }, visible);

        var all = MenuNode.Flatten(MenuService.Filter(tree, Snapshot(superAdmin: true), rules)).Select(x => x.Node.Title).ToList();
        Assert.DoesNotContain("Hidden", all);
        Assert.Contains("Roles", all);
    }

    [Fact]
    public void Menu_tree_cuts_cycles()
    {
        var tree = MenuNode.BuildTree(new[] { Node(1, 2, "A", "/a"), Node(2, 1, "B", "/b"), Node(3, null, "C", "/c") });
        Assert.Equal(new[] { "C" }, MenuNode.Flatten(tree).Select(x => x.Node.Title));
    }

    private static MenuNode Node(int id, int? parent, string title, string? url, int[]? roles = null, int? permissionId = null, bool active = true) =>
        new()
        {
            Id = id, ParentId = parent, Title = title, Icon = "icon-bars", Url = url, IsActive = active,
            PermissionId = permissionId, RoleIds = (roles ?? Array.Empty<int>()).ToFrozenSet(),
        };

    internal static AccessSnapshot Snapshot(
        bool superAdmin = false, bool wildcard = false, bool active = true, int[]? permissionIds = null, string[]? slugs = null) =>
        new()
        {
            UserId = 42, UserName = "u", DisplayName = "U", IsActive = active, MustChangePassword = false, SecurityStamp = "s",
            IsSuperAdmin = superAdmin, HasWildcard = wildcard,
            RoleIds = FrozenSet<int>.Empty, RoleSlugs = FrozenSet<string>.Empty,
            PermissionIds = (permissionIds ?? Array.Empty<int>()).ToFrozenSet(),
            PermissionSlugs = (slugs ?? Array.Empty<string>()).ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            Version = "v",
        };
}
