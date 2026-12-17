using System.Text;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;

namespace EndPointBlank.AspNetCore;

/// <summary>The one place a <see cref="RouteEndpoint"/> becomes the path that is registered and authorized.</summary>
internal static class RouteEndpointPatterns
{
    /// <summary>
    /// The endpoint's normalized pattern, or <c>null</c> when it has none. A conventionally routed MVC action
    /// shares its route's template (<c>{controller}/{action}/{id?}</c>) with every other action, so the values
    /// the endpoint requires (controller, action, area) are substituted into it: <c>/Home/Index/{id}</c>.
    /// Attribute-routed and minimal API endpoints have no such parameters and are rendered from their template
    /// unchanged.
    /// </summary>
    public static string? Pattern(RouteEndpoint endpoint)
    {
        var pattern = endpoint.RoutePattern;
        if (pattern.RawText is null)
        {
            return null;
        }

        if (!pattern.Parameters.Any(p => Required(pattern, p.Name) is not null))
        {
            return RoutePatterns.Normalize(pattern.RawText);
        }

        var path = new StringBuilder();
        foreach (var segment in pattern.PathSegments)
        {
            path.Append('/');
            foreach (var part in segment.Parts)
            {
                switch (part)
                {
                    case RoutePatternLiteralPart literal:
                        path.Append(literal.Content);
                        break;
                    case RoutePatternSeparatorPart separator:
                        path.Append(separator.Content);
                        break;
                    case RoutePatternParameterPart parameter:
                        path.Append(Required(pattern, parameter.Name) ?? "{" + parameter.Name + "}");
                        break;
                }
            }
        }

        return RoutePatterns.Normalize(path.ToString());
    }

    private static string? Required(RoutePattern pattern, string name) =>
        pattern.RequiredValues.TryGetValue(name, out var value) && value?.ToString() is { Length: > 0 } text ? text : null;
}
