using System.Text;
using Microsoft.AspNetCore.Authorization;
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
    /// <summary>True when only super administrators can reach the endpoint.</summary>
    public bool IsUncovered => !AllowAnonymous && !SkipUrlPermission && CoveredBy.Count == 0;
}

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

    public async Task<IReadOnlyList<EndpointInfo>> ListAsync(bool onlyProtected = true, CancellationToken ct = default)
    {
        var rules = await _access.GetRulesAsync(ct);
        var result = new List<EndpointInfo>();

        foreach (var endpoint in _endpoints.Endpoints.OfType<RouteEndpoint>())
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
                covered));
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
