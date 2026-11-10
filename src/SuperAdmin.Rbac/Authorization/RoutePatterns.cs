using System.Text;
using System.Text.RegularExpressions;

namespace SuperAdmin.Rbac.Authorization;

/// <summary>Normalizes request paths and patterns the same way: one leading slash, no trailing slash, no double slashes.</summary>
public static class PathNormalizer
{
    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "/";
        }

        var p = path.Trim();
        while (p.Contains("//", StringComparison.Ordinal))
        {
            p = p.Replace("//", "/", StringComparison.Ordinal);
        }

        return "/" + p.Trim('/');
    }
}

/// <summary>
/// Compiles a path pattern to a regular expression.
/// <list type="bullet">
/// <item><c>*</c> matches any characters, including <c>/</c> (compatible with the Laravel package).</item>
/// <item><c>{name}</c> matches exactly one path segment.</item>
/// <item>Matching is case-insensitive; trailing slashes are ignored.</item>
/// </list>
/// </summary>
public static class RoutePatternCompiler
{
    public static Regex Compile(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            throw new FormatException("Path pattern is empty.");
        }

        var p = pattern.Trim() == "*" ? "*" : PathNormalizer.Normalize(pattern);
        if (p == "/*")
        {
            p = "*";
        }

        var sb = new StringBuilder("^");
        for (var i = 0; i < p.Length; i++)
        {
            var c = p[i];
            if (c == '*')
            {
                sb.Append(".*");
                continue;
            }

            if (c == '{')
            {
                var end = p.IndexOf('}', i);
                if (end < 0)
                {
                    throw new FormatException($"Unclosed '{{' in pattern '{pattern}'.");
                }

                if (end == i + 1)
                {
                    throw new FormatException($"Empty parameter '{{}}' in pattern '{pattern}'.");
                }

                sb.Append("[^/]+");
                i = end;
                continue;
            }

            if (c == '}')
            {
                throw new FormatException($"Unexpected '}}' in pattern '{pattern}'.");
            }

            sb.Append(Regex.Escape(c.ToString()));
        }

        sb.Append('$');

        return new Regex(
            sb.ToString(),
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }

    public static bool TryValidate(string pattern, out string? error)
    {
        try
        {
            Compile(pattern);
            error = null;
            return true;
        }
        catch (FormatException ex)
        {
            error = ex.Message;
            return false;
        }
    }
}

/// <summary>Parses the one-rule-per-line text format used in the admin panel.</summary>
/// <remarks>
/// Accepted forms: <c>/admin/posts</c>, <c>GET /admin/posts</c>, <c>GET,POST /admin/posts/*</c>,
/// <c>GET,POST:/admin/posts</c> (Laravel style), <c>ANY /admin/posts</c>, <c>*</c>.
/// </remarks>
public static class RouteRuleParser
{
    public static readonly string[] AllowedMethods = { "GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS", "HEAD" };

    private static readonly Regex LineRegex = new(@"^(?<m>[A-Za-z]+(\s*,\s*[A-Za-z]+)*)\s*[:\s]\s*(?<p>\S.*)$", RegexOptions.CultureInvariant);

    public sealed record ParsedRule(string Methods, string Pattern);

    public static IReadOnlyList<ParsedRule> ParseLines(string? text, out List<string> errors)
    {
        errors = new List<string>();
        var result = new List<ParsedRule>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        var lineNo = 0;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            lineNo++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (TryParse(line, out var rule, out var error))
            {
                result.Add(rule!);
            }
            else
            {
                errors.Add($"Line {lineNo}: {error}");
            }
        }

        return result;
    }

    public static bool TryParse(string line, out ParsedRule? rule, out string? error)
    {
        rule = null;
        line = line.Trim();
        var methods = "";
        var pattern = line;

        var m = LineRegex.Match(line);
        if (m.Success)
        {
            var parts = m.Groups["m"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.ToUpperInvariant()).ToList();
            if (parts.Count == 1 && parts[0] == "ANY")
            {
                pattern = m.Groups["p"].Value.Trim();
            }
            else
            {
                var invalid = parts.FirstOrDefault(x => !AllowedMethods.Contains(x));
                if (invalid is not null)
                {
                    error = $"Unknown HTTP method '{invalid}'.";
                    return false;
                }

                methods = NormalizeMethods(parts);
                pattern = m.Groups["p"].Value.Trim();
            }
        }

        if (!RoutePatternCompiler.TryValidate(pattern, out error))
        {
            return false;
        }

        rule = new ParsedRule(methods, pattern == "*" ? "*" : PathNormalizer.Normalize(pattern));
        return true;
    }

    public static string NormalizeMethods(IEnumerable<string> methods) =>
        string.Join(",", methods.Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct());

    public static string Format(string methods, string pattern) =>
        string.IsNullOrWhiteSpace(methods) ? pattern : $"{methods} {pattern}";
}

/// <summary>A permission route rule compiled for fast matching.</summary>
public sealed class CompiledRouteRule
{
    public CompiledRouteRule(int permissionId, string permissionSlug, string methods, string pattern)
    {
        PermissionId = permissionId;
        PermissionSlug = permissionSlug;
        MethodsText = methods ?? "";
        Pattern = pattern;
        var list = MethodsText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Methods = list.Length == 0 ? null : new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
        Regex = RoutePatternCompiler.Compile(pattern);
    }

    public int PermissionId { get; }
    public string PermissionSlug { get; }
    public string MethodsText { get; }
    public string Pattern { get; }

    /// <summary>Null means any method.</summary>
    public IReadOnlySet<string>? Methods { get; }

    public Regex Regex { get; }

    /// <summary>HEAD requests also match rules that allow GET.</summary>
    public bool MatchesMethod(string method) =>
        Methods is null
        || Methods.Contains(method)
        || (string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase) && Methods.Contains("GET"));

    /// <param name="method">HTTP method of the request.</param>
    /// <param name="normalizedPath">Path already passed through <see cref="PathNormalizer.Normalize"/>.</param>
    public bool IsMatch(string method, string normalizedPath) => MatchesMethod(method) && Regex.IsMatch(normalizedPath);
}

/// <summary>All route rules of all permissions, compiled once per RBAC version.</summary>
public sealed class CompiledRuleSet
{
    public CompiledRuleSet(string version, IReadOnlyList<CompiledRouteRule> rules)
    {
        Version = version;
        Rules = rules;
    }

    public string Version { get; }
    public IReadOnlyList<CompiledRouteRule> Rules { get; }

    public IEnumerable<CompiledRouteRule> Match(string method, string path)
    {
        var normalized = PathNormalizer.Normalize(path);
        return Rules.Where(r => r.IsMatch(method, normalized));
    }
}
