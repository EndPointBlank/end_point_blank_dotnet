using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EndPointBlank;

/// <summary>
/// Formats the deprecation facts returned by an authorize call into the standard response headers:
/// <c>Deprecation</c> (RFC 9745, <c>@1688169599</c>) and <c>Sunset</c> (RFC 8594, an HTTP-date).
/// </summary>
public static class DeprecationHeaders
{
    /// <summary>The <c>Deprecation</c> header name.</summary>
    public const string Deprecation = "Deprecation";

    /// <summary>The <c>Sunset</c> header name.</summary>
    public const string Sunset = "Sunset";

    private static readonly Regex IsoDate = new(@"\A\d{4}-\d{2}-\d{2}", RegexOptions.CultureInvariant);

    /// <summary><c>@1688169599</c>: no quotes, no sub-second precision.</summary>
    /// <param name="moment">The moment.</param>
    /// <returns>The header value.</returns>
    public static string DeprecationValue(DateTimeOffset moment) =>
        "@" + moment.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

    /// <summary><c>Sat, 31 Dec 2018 23:59:59 GMT</c>: zero-padded day, always GMT, never localized.</summary>
    /// <param name="moment">The moment.</param>
    /// <returns>The header value.</returns>
    public static string SunsetValue(DateTimeOffset moment) =>
        moment.ToUniversalTime().ToString("ddd, dd MMM yyyy HH:mm:ss 'GMT'", CultureInfo.InvariantCulture);

    /// <summary>Header name to value for a deprecation block; empty when there is nothing to say.</summary>
    /// <param name="deprecation">The authorize answer's <c>deprecation</c> block.</param>
    /// <returns>The headers.</returns>
    public static IReadOnlyDictionary<string, string> Build(JsonObject? deprecation)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (deprecation is null)
        {
            return headers;
        }

        if (Parse(deprecation["deprecated_at"]) is { } deprecatedAt)
        {
            headers[Deprecation] = DeprecationValue(deprecatedAt);
        }

        if (Parse(deprecation["sunset_at"]) is { } sunsetAt)
        {
            headers[Sunset] = SunsetValue(sunsetAt);
        }

        return headers;
    }

    /// <summary>
    /// Adds the deprecation headers through <paramref name="add"/> for each one <paramref name="exists"/>
    /// says the response does not already carry. Never throws: a malformed timestamp is worth no header,
    /// not a failed response.
    /// </summary>
    /// <param name="deprecation">The deprecation block.</param>
    /// <param name="exists">Whether the response already has a header (case-insensitive).</param>
    /// <param name="add">Adds a header.</param>
    public static void Apply(JsonObject? deprecation, Func<string, bool> exists, Action<string, string> add)
    {
        try
        {
            foreach (var (name, value) in Build(deprecation))
            {
                if (!exists(name))
                {
                    add(name, value);
                }
            }
        }
        catch (Exception)
        {
            // Defensive: never raise into a response that already succeeded.
        }
    }

    /// <summary>
    /// Parses a timestamp, answering <c>null</c> for anything unusable. Only ISO 8601 strings are accepted:
    /// a number would turn into a plausible-looking 1970 date.
    /// </summary>
    internal static DateTimeOffset? Parse(JsonNode? value)
    {
        if (value is not JsonValue json || !json.TryGetValue<string>(out var text) || string.IsNullOrEmpty(text) || !IsoDate.IsMatch(text))
        {
            return null;
        }

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed
            : null;
    }
}
