using System.Text;

namespace EndPointBlank.Truncation;

/// <summary>Byte-aware string truncation that never splits a UTF-8 sequence.</summary>
public static class StringTruncator
{
    /// <summary>The default byte limit.</summary>
    public const int DefaultLimit = 1000;

    /// <summary>The default marker appended to a truncated string.</summary>
    public const string DefaultSuffix = "<truncated>";

    /// <summary>
    /// Truncates <paramref name="value"/> so its UTF-8 length does not exceed <paramref name="limit"/>,
    /// appending <paramref name="suffix"/> when it was cut. <c>null</c> answers <c>""</c>.
    /// </summary>
    /// <param name="value">The string.</param>
    /// <param name="limit">The byte budget, suffix included.</param>
    /// <param name="suffix">The marker.</param>
    /// <returns>The bounded string.</returns>
    public static string Truncate(string? value, int limit = DefaultLimit, string suffix = DefaultSuffix)
    {
        if (value is null)
        {
            return string.Empty;
        }

        if (Encoding.UTF8.GetByteCount(value) <= limit)
        {
            return value;
        }

        var budget = Math.Max(0, limit - Encoding.UTF8.GetByteCount(suffix));
        return Utf8Prefix(value, budget) + suffix;
    }

    /// <summary>The longest prefix of <paramref name="value"/> whose UTF-8 encoding fits in <paramref name="maxBytes"/>.</summary>
    internal static string Utf8Prefix(string value, int maxBytes)
    {
        var bytes = 0;
        var i = 0;
        while (i < value.Length)
        {
            var width = char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]) ? 2 : 1;
            var size = Encoding.UTF8.GetByteCount(value.AsSpan(i, width));
            if (bytes + size > maxBytes)
            {
                break;
            }

            bytes += size;
            i += width;
        }

        return value[..i];
    }
}
