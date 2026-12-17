namespace EndPointBlank;

/// <summary>
/// The part of a caller's URL the SDK may keep, send to intake, or log.
/// </summary>
public static class TargetUrl
{
    /// <summary>
    /// Reduces <paramref name="value"/> to scheme, host (IPv6 in brackets), port when it is not the
    /// scheme's default, and path — or <c>null</c> when it cannot be, or is not an http or https URL.
    /// </summary>
    /// <remarks>
    /// Userinfo, query and fragment can carry a secret and intake needs none of them, so they are removed
    /// before the URL reaches a token request, a cache key, a log line or an error. Scheme and host are
    /// lowercased and an empty or default port (<c>:80</c> for http, <c>:443</c> for https) is dropped;
    /// the path keeps the caller's spelling. Surrounding whitespace is trimmed.
    /// </remarks>
    /// <param name="value">The URL the caller is about to call.</param>
    /// <returns>The stripped URL, or <c>null</c> when no request may be made for it.</returns>
    public static string? Strip(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        // As a WHATWG parser (and Python's urlsplit) does: tabs and line breaks are dropped.
        var text = value.Trim().Replace("\t", string.Empty, StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal);

        var schemeEnd = text.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd <= 0)
        {
            return null;
        }

        var scheme = text[..schemeEnd].ToLowerInvariant();
        int defaultPort;
        if (scheme == "http")
        {
            defaultPort = 80;
        }
        else if (scheme == "https")
        {
            defaultPort = 443;
        }
        else
        {
            return null;
        }

        var rest = text[(schemeEnd + 3)..];
        var authorityEnd = rest.IndexOfAny(['/', '?', '#']);
        var authority = authorityEnd < 0 ? rest : rest[..authorityEnd];
        var afterAuthority = authorityEnd < 0 ? string.Empty : rest[authorityEnd..];
        var pathEnd = afterAuthority.IndexOfAny(['?', '#']);
        var path = pathEnd < 0 ? afterAuthority : afterAuthority[..pathEnd];

        var at = authority.LastIndexOf('@');
        var hostPort = at < 0 ? authority : authority[(at + 1)..];

        string host;
        string port;
        if (hostPort.StartsWith('['))
        {
            var close = hostPort.IndexOf(']');
            if (close < 0)
            {
                return null;
            }

            host = hostPort[1..close];
            var after = hostPort[(close + 1)..];
            if (after.Length == 0)
            {
                port = string.Empty;
            }
            else if (after[0] == ':')
            {
                port = after[1..];
            }
            else
            {
                return null;
            }
        }
        else
        {
            var colon = hostPort.IndexOf(':');
            host = colon < 0 ? hostPort : hostPort[..colon];
            port = colon < 0 ? string.Empty : hostPort[(colon + 1)..];
        }

        host = host.ToLowerInvariant();
        if (host.Length == 0)
        {
            return null;
        }

        int? portNumber = null;
        if (port.Length > 0)
        {
            if (!port.All(char.IsAsciiDigit) || !int.TryParse(port, out var parsed) || parsed < 1 || parsed > 65535)
            {
                return null;
            }

            portNumber = parsed;
        }

        if (host.Contains(':', StringComparison.Ordinal))
        {
            host = "[" + host + "]";
        }

        if (portNumber is { } p && p != defaultPort)
        {
            host = host + ":" + p.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return scheme + "://" + host + path;
    }
}
