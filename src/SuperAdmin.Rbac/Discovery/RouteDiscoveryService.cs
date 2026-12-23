using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using SuperAdmin.Rbac.Authorization;

namespace SuperAdmin.Rbac.Discovery;

/// <summary>An application endpoint and the permissions whose URL rules cover it.</summary>
public sealed record EndpointInfo(
    string Pattern,
    string Methods,
    string DisplayName,
    bool AllowAnonymous,
    bool SkipUrlPermission,
    bool HasParameters,
    IReadOnlyList<string> CoveredBy)
{
    /// <summary>True when only super administrators, and holders of "All permissions", can reach the endpoint.</summary>
    public bool IsUncovered => !AllowAnonymous && !SkipUrlPermission && CoveredBy.Count == 0;

    /// <summary>True for a page that a browser opens: a Razor Page, a controller action or a Blazor page, reached with GET and without parameters.</summary>
    public bool IsPage { get; init; }
}

/// <summary>A permission for an endpoint, such as <c>posts.edit</c> for <c>/admin/posts/{id}/edit</c>.</summary>
public sealed record PermissionSuggestion(string Slug, string Name, string Group);

/// <summary>Lists the real endpoints of the host app (controllers, Razor Pages, Minimal APIs).</summary>
public sealed class RouteDiscoveryService
{
    private readonly EndpointDataSource _endpoints;
    private readonly IAccessService _access;
    private readonly SuperAdminRequestClassifier _classifier;

    public RouteDiscoveryService(EndpointDataSource endpoints, IAccessService access, SuperAdminRequestClassifier classifier)
    {
        _endpoints = endpoints;
        _access = access;
        _classifier = classifier;
    }

    public Task<IReadOnlyList<EndpointInfo>> ListAsync(bool onlyProtected = true, CancellationToken ct = default) =>
        ListAsync(_endpoints.Endpoints, onlyProtected, ct);

    /// <summary>Suggests a permission from the path and the methods of an endpoint.</summary>
    public PermissionSuggestion Suggest(EndpointInfo endpoint)
    {
        var prefix = _classifier.Paths.Base.Trim('/');
        var segments = endpoint.Pattern.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(s => !s.Contains('{') && s != "*")
            .Select(s => Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-'))
            .Where(s => s.Length > 0)
            .ToList();
        if (segments.Count > 0 && segments[0] == prefix.ToLowerInvariant())
        {
            segments.RemoveAt(0);
        }

        if (segments.Count == 0)
        {
            return new PermissionSuggestion("dashboard", "Dashboard", "General");
        }

        var methods = endpoint.Methods.Split(',');
        var action = segments.Count > 1 ? string.Join('.', segments.Skip(1))
            : methods.Contains("GET") ? (endpoint.HasParameters ? "view" : "list") // a Blazor page takes GET and POST
            : methods.Contains("DELETE") ? "delete"
            : methods.Contains("PUT") || methods.Contains("PATCH") || (methods.Contains("POST") && endpoint.HasParameters) ? "edit"
            : methods.Contains("POST") ? "create"
            : endpoint.HasParameters ? "view" : "list";
        var resource = segments[0];
        return new PermissionSuggestion($"{resource}.{action}", Words(action + " " + resource), Words(resource));

        static string Words(string text) =>
            CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text.Replace('.', ' ').Replace('-', ' '));
    }

    internal async Task<IReadOnlyList<EndpointInfo>> ListAsync(IEnumerable<Endpoint> endpoints, bool onlyProtected, CancellationToken ct)
    {
        var rules = await _access.GetRulesAsync(ct);
        var result = new List<EndpointInfo>();

        foreach (var endpoint in endpoints.OfType<RouteEndpoint>())
        {
            var (pattern, sample, hasParameters) = Describe(endpoint.RoutePattern);
            if (pattern.EndsWith("/index", StringComparison.OrdinalIgnoreCase))
            {
                continue; // Razor Pages duplicate route of an Index page
            }

            var samplePath = PathNormalizer.Normalize(sample);
            if (onlyProtected && !_classifier.IsInScope(samplePath))
            {
                continue;
            }

            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
            var methodsText = methods is { Count: > 0 } ? string.Join(",", methods) : "ANY";

            var covered = rules.Rules
                .Where(r => r.PermissionSlug != "*") // "All permissions" covers everything, so it says nothing about an endpoint
                .Where(r => (methods is null || methods.Count == 0 || methods.Any(r.MatchesMethod)) && r.Regex.IsMatch(samplePath))
                .Select(r => r.PermissionSlug)
                .Distinct()
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToList();

            result.Add(new EndpointInfo(
                pattern,
                methodsText,
                endpoint.DisplayName ?? pattern,
                endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null || _classifier.IsAnonymous(samplePath),
                endpoint.Metadata.GetMetadata<SkipUrlPermissionAttribute>() is not null,
                hasParameters,
                covered)
            {
                IsPage = !hasParameters
                         && (methods is null || methods.Count == 0 || methods.Contains("GET"))
                         && (endpoint.Metadata.GetMetadata<ActionDescriptor>() is not null || endpoint.Metadata.GetMetadata<ComponentTypeMetadata>() is not null)
                         && endpoint.Metadata.GetMetadata<IApiBehaviorMetadata>() is null,
            });
        }

        return result
            .DistinctBy(e => (e.Pattern.ToLowerInvariant(), e.Methods))
            .OrderBy(e => e.Pattern, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Methods, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Converts a route template to a permission pattern (<c>{id:int}</c> → <c>{id}</c>, catch-all → <c>*</c>).</summary>
    internal static (string Pattern, string Sample, bool HasParameters) Describe(RoutePattern route)
    {
        var pattern = new StringBuilder();
        var sample = new StringBuilder();
        var hasParameters = false;

        foreach (var segment in route.PathSegments)
        {
            pattern.Append('/');
            sample.Append('/');
            foreach (var part in segment.Parts)
            {
                switch (part)
                {
                    case RoutePatternLiteralPart literal:
                        pattern.Append(literal.Content);
                        sample.Append(literal.Content);
                        break;
                    case RoutePatternSeparatorPart separator:
                        pattern.Append(separator.Content);
                        sample.Append(separator.Content);
                        break;
                    case RoutePatternParameterPart parameter:
                        hasParameters = true;
                        if (parameter.IsCatchAll)
                        {
                            pattern.Append('*');
                            sample.Append('x');
                        }
                        else
                        {
                            pattern.Append('{').Append(parameter.Name).Append('}');
                            sample.Append('1');
                        }

                        break;
                }
            }
        }

        var p = pattern.Length == 0 ? "/" : pattern.ToString();
        return (p, sample.Length == 0 ? "/" : sample.ToString(), hasParameters);
    }
}
