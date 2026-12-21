using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticAssets;
using Microsoft.Extensions.Options;

namespace SuperAdmin.Rbac.Authorization;

/// <summary>Decides, per request path, whether the guard applies, whether login is needed and whether it is an API call.</summary>
public sealed class SuperAdminRequestClassifier
{
    private static readonly string[] DefaultLogMethods = { "POST", "PUT", "PATCH", "DELETE" };

    private static readonly string[] DefaultRedactKeys =
    {
        "password", "passwd", "secret", "token", "apikey", "api_key", "authorization", "__requestverificationtoken", "twofactorcode",
    };

    // Blazor script (/_framework/blazor.web.js), hub (/_blazor) and its negotiate/disconnect/initializers endpoints.
    private static readonly Regex[] FrameworkPaths =
        new[] { "/_framework/*", "/_blazor", "/_blazor/*" }.Select(RoutePatternCompiler.Compile).ToArray();

    private readonly bool _skipAssets;
    private readonly bool _twoFactorRequired;
    private readonly ProtectionScope _scope;
    private readonly string[] _scopePaths;
    private readonly Regex[] _anonymous;
    private readonly HashSet<string> _stylesheets;
    private readonly Regex[] _api;
    private readonly Regex[] _logExcept;
    private readonly HashSet<string> _logMethods;
    private readonly string[] _redactKeys;

    public SuperAdminRequestClassifier(IOptions<SuperAdminOptions> options)
    {
        var o = options.Value;
        Paths = new SuperAdminPaths(o);
        _scope = o.Protection.Scope;
        _skipAssets = o.Protection.SkipUrlRulesForAssets;
        _twoFactorRequired = o.Auth.TwoFactor == TwoFactorMode.Required;

        _scopePaths = (o.Protection.Paths.Count > 0 ? o.Protection.Paths : new List<string> { Paths.Dashboard })
            .Select(PathNormalizer.Normalize)
            .ToArray();

        _anonymous = new[] { Paths.Login, Paths.TwoFactor, Paths.Denied, "/_content/*", "/favicon.ico" }
            .Concat(o.Protection.AnonymousPaths)
            .Select(RoutePatternCompiler.Compile)
            .ToArray();

        // UI:Stylesheets load on the sign-in page, before anyone is signed in.
        _stylesheets = SuperAdminAssets.ExtraStylesheets(o.UI)
            .Select(LocalPath)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        _api = (o.Protection.ApiPaths.Count > 0 ? o.Protection.ApiPaths : new List<string> { Paths.Api + "/*" })
            .Select(RoutePatternCompiler.Compile)
            .ToArray();

        _logExcept = new[] { Paths.Logs, Paths.Logs + "/*" }
            .Concat(o.OperationLog.Except)
            .Select(RoutePatternCompiler.Compile)
            .ToArray();

        _logMethods = new HashSet<string>(
            o.OperationLog.Methods.Count > 0 ? o.OperationLog.Methods : DefaultLogMethods,
            StringComparer.OrdinalIgnoreCase);

        _redactKeys = DefaultRedactKeys
            .Concat(o.OperationLog.RedactKeys.Select(k => k.ToLowerInvariant()))
            .Distinct()
            .ToArray();
    }

    public SuperAdminPaths Paths { get; }

    public bool IsInScope(string normalizedPath)
    {
        if (_scope == ProtectionScope.All)
        {
            return true;
        }

        foreach (var p in _scopePaths)
        {
            if (p == "/"
                || normalizedPath.Equals(p, StringComparison.OrdinalIgnoreCase)
                || normalizedPath.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public bool IsAnonymous(string normalizedPath) =>
        _anonymous.Any(r => r.IsMatch(normalizedPath)) || _stylesheets.Contains(normalizedPath);

    /// <summary>
    /// <see cref="IsAnonymous(string)"/>, plus the fingerprinted URL of a <c>UI:Stylesheets</c> file
    /// (<c>/app.abc123.css</c> served by <c>MapStaticAssets()</c> for <c>~/app.css</c>).
    /// </summary>
    public bool IsAnonymous(string normalizedPath, Endpoint? endpoint) =>
        IsAnonymous(normalizedPath)
        || (_stylesheets.Count > 0
            && endpoint?.Metadata.GetMetadata<StaticAssetDescriptor>() is { } asset
            && _stylesheets.Contains(PathNormalizer.Normalize("/" + asset.AssetPath)));

    // "~/css/a.css?v=2" -> "/css/a.css". Absolute and protocol-relative URLs are not ours: null.
    private static string? LocalPath(string href)
    {
        var path = href.StartsWith("~/", StringComparison.Ordinal) ? href[1..] : href;
        if (!path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal))
        {
            return null;
        }

        var end = path.IndexOfAny(new[] { '?', '#' });
        return PathNormalizer.Normalize(end >= 0 ? path[..end] : path);
    }

    /// <summary>
    /// A static asset endpoint or a Blazor framework request (script, hub, negotiate) that needs login but no URL rule.
    /// See <see cref="ProtectionOptions.SkipUrlRulesForAssets"/>.
    /// </summary>
    public bool IsAssetRequest(string normalizedPath, Endpoint? endpoint) =>
        _skipAssets
        && (endpoint?.Metadata.GetMetadata<StaticAssetDescriptor>() is not null
            || FrameworkPaths.Any(r => r.IsMatch(normalizedPath)));

    public bool IsApi(HttpRequest request)
    {
        var path = PathNormalizer.Normalize(request.Path);
        if (_api.Any(r => r.IsMatch(path)))
        {
            return true;
        }

        if (string.Equals(request.Headers.XRequestedWith, "XMLHttpRequest", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var accept = request.Headers.Accept.ToString();
        return accept.Contains("application/json", StringComparison.OrdinalIgnoreCase)
               && !accept.Contains("text/html", StringComparison.OrdinalIgnoreCase);
    }

    public bool IsPasswordChangeAllowedPath(string normalizedPath) =>
        normalizedPath.Equals(Paths.ChangePassword, StringComparison.OrdinalIgnoreCase)
        || normalizedPath.Equals(Paths.Logout, StringComparison.OrdinalIgnoreCase);

    /// <summary><c>Auth:TwoFactor</c> is Required and the user has not set up an authenticator app yet.</summary>
    public bool RequiresTwoFactorSetup(AccessSnapshot user) => _twoFactorRequired && !user.TwoFactorEnabled;

    public bool IsTwoFactorSetupAllowedPath(string normalizedPath) =>
        normalizedPath.Equals(Paths.TwoFactorSetup, StringComparison.OrdinalIgnoreCase)
        || normalizedPath.Equals(Paths.Logout, StringComparison.OrdinalIgnoreCase);

    public bool ShouldLogMethod(string method) => _logMethods.Contains(method);

    public bool IsLogExcluded(string normalizedPath) => _logExcept.Any(r => r.IsMatch(normalizedPath));

    public bool ShouldRedact(string key)
    {
        var k = key.ToLowerInvariant();
        return _redactKeys.Any(r => k.Contains(r, StringComparison.Ordinal));
    }
}
