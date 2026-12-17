using System.Collections.Frozen;

namespace EndPointBlank;

/// <summary>
/// Headers the SDK never sends to EndPointBlank. Request and response records drop them before any
/// masking rule or hook runs, so nothing can bring them back. Every SDK and intake drop this same set.
/// </summary>
public static class SensitiveHeaders
{
    /// <summary>Lower-cased names of the headers left out of every request and response record.</summary>
    public static readonly FrozenSet<string> Names = new[]
    {
        "authorization",
        "proxy-authorization",
        "cookie",
        "set-cookie",
        "x-api-key",
        "api-key",
        "x-auth-token",
        "x-access-token",
        "x-refresh-token",
        "x-amz-security-token",
        "x-csrf-token",
        "x-xsrf-token",
        "x-goog-api-key",
        "ocp-apim-subscription-key",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a header called <paramref name="name"/>, in any letter case, is never sent.</summary>
    /// <param name="name">The header name.</param>
    /// <returns><c>true</c> when it is dropped.</returns>
    public static bool IsSensitive(string? name) => name is not null && Names.Contains(name);

    /// <summary>A new dictionary of <paramref name="headers"/> without any sensitive header. Never mutates its argument.</summary>
    /// <param name="headers">The headers, or <c>null</c>.</param>
    /// <returns>The remaining headers, in their original order.</returns>
    public static IReadOnlyList<KeyValuePair<string, string>> Without(IEnumerable<KeyValuePair<string, string>>? headers) =>
        headers is null ? Array.Empty<KeyValuePair<string, string>>() : headers.Where(h => !IsSensitive(h.Key)).ToList();
}
