using System.Text.RegularExpressions;

namespace EndPointBlank;

/// <summary>
/// Finds the API version of an incoming request, checking in order: the configured
/// <see cref="EndPointBlankOptions.VersionFinder"/> hook; <c>Accept</c> (<c>application/vnd.api.v1+json</c>);
/// <c>X-Api-Version</c> (<c>v1</c>); <c>Content-Type</c> (vnd); the <c>version</c> query parameter; a
/// <c>/v1/</c> path segment. Answers the number (e.g. <c>"1"</c>) or <c>null</c>.
/// </summary>
public static class VersionFinder
{
    private static readonly Regex VndVersion = new(@"application/vnd\.\w+\.v(\d+)", RegexOptions.CultureInvariant);
    private static readonly Regex XApiVersion = new(@"v(\d+)", RegexOptions.CultureInvariant);
    private static readonly Regex PathVersion = new(@"/v(\d+)/", RegexOptions.CultureInvariant);

    /// <summary>The version of <paramref name="request"/>, or <c>null</c>.</summary>
    /// <param name="request">The request.</param>
    /// <param name="options">The options carrying an optional custom finder.</param>
    /// <returns>The version.</returns>
    public static string? Find(InboundRequest request, EndPointBlankOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (options?.VersionFinder is { } custom)
        {
            return custom(request);
        }

        return Extract(request.Header("Accept"), VndVersion)
            ?? Extract(request.Header("X-Api-Version"), XApiVersion)
            ?? Extract(request.Header("Content-Type"), VndVersion)
            ?? FromQuery(request.QueryString)
            ?? Extract(request.Path, PathVersion);
    }

    private static string? Extract(string? value, Regex pattern)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        var match = pattern.Match(value);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string? FromQuery(string? query)
    {
        if (string.IsNullOrEmpty(query))
        {
            return null;
        }

        foreach (var part in query.TrimStart('?').Split('&'))
        {
            if (part.StartsWith("version=", StringComparison.Ordinal) && Extract(part["version=".Length..], XApiVersion) is { } version)
            {
                return version;
            }
        }

        return null;
    }
}
