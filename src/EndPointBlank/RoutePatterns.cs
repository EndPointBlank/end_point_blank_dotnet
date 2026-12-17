using System.Text.RegularExpressions;

namespace EndPointBlank;

/// <summary>
/// Renders a route template the way an endpoint path is registered and authorized:
/// <c>students/{id:int}</c> becomes <c>/students/{id}</c>.
/// </summary>
/// <remarks>
/// This is the SDK's only spelling of the conversion. Intake matches <c>path</c> exactly, so registering
/// one spelling and authorizing with another resolves to no endpoint and is refused as a grant failure.
/// Constraints (<c>:int</c>), defaults (<c>=5</c>), optional markers (<c>?</c>) and catch-all stars
/// (<c>*</c>, <c>**</c>) are removed; Flask/Django-style <c>&lt;int:id&gt;</c> is accepted too.
/// </remarks>
public static class RoutePatterns
{
    private static readonly Regex AspNetParameter = new(@"\{\*{0,2}([^{}:=?]+)[^{}]*\}", RegexOptions.CultureInvariant);
    private static readonly Regex AngleParameter = new(@"<(?:[^:>]+:)?([^>]+)>", RegexOptions.CultureInvariant);

    /// <summary>The normalized pattern, always with a leading slash.</summary>
    /// <param name="pattern">A route template.</param>
    /// <returns>The normalized path.</returns>
    public static string Normalize(string? pattern)
    {
        var text = pattern ?? string.Empty;
        text = AngleParameter.Replace(text, "{$1}");
        text = AspNetParameter.Replace(text, m => "{" + m.Groups[1].Value.Trim() + "}");
        return "/" + text.TrimStart('/');
    }
}
