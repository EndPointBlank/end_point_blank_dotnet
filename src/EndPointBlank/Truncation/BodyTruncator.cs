using System.Text;

namespace EndPointBlank.Truncation;

/// <summary>Bounds a captured body by its content type: JSON, XML, or plain text.</summary>
public static class BodyTruncator
{
    /// <summary>
    /// <paramref name="body"/> unchanged when it fits in <paramref name="limit"/> bytes; otherwise pruned with
    /// <see cref="FastJsonTruncator"/> (JSON), <see cref="XmlTruncator"/> (XML) or <see cref="StringTruncator"/>.
    /// </summary>
    /// <param name="body">The body text.</param>
    /// <param name="contentType">The body's content type, if known.</param>
    /// <param name="limit">The byte budget.</param>
    /// <returns>The bounded body.</returns>
    public static string? Truncate(string? body, string? contentType, int limit)
    {
        if (body is null || Encoding.UTF8.GetByteCount(body) <= limit)
        {
            return body;
        }

        var type = contentType?.ToLowerInvariant() ?? string.Empty;
        if (type.Contains("json", StringComparison.Ordinal))
        {
            return FastJsonTruncator.Truncate(body, limit);
        }

        if (type.Contains("xml", StringComparison.Ordinal))
        {
            return XmlTruncator.Truncate(body, limit);
        }

        return StringTruncator.Truncate(body, limit);
    }
}
