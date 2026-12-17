using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace EndPointBlank;

/// <summary>The base URL the caller used, field by field. A field that could not be resolved is <c>null</c> and left off the wire.</summary>
/// <param name="Scheme">The scheme, lowercased.</param>
/// <param name="Host">The host, lowercased; an IPv6 literal keeps its brackets.</param>
/// <param name="Port">The port, unless it is the scheme's default.</param>
public sealed record ReportedBaseUrl(string? Scheme, string? Host, int? Port);

/// <summary>
/// Resolves the base URL the caller used — scheme, host and port — the same way every EndPointBlank SDK
/// does, so all of them answer identically for the same request.
/// </summary>
/// <remarks>
/// Forwarded headers are honored when <c>trustProxyHeaders</c> is on, taking the LAST hop. A forwarded
/// header whose last hop does not parse for its field is ignored as if absent. Only a valid
/// <c>X-Forwarded-Proto</c> or <c>X-Forwarded-Port</c> marks the request as proxied (suppressing the
/// connection's own scheme and port); <c>X-Forwarded-Host</c> does not. A port is never reported without a scheme.
/// </remarks>
public static class BaseUrlResolver
{
    private const int MaxHostBytes = 253;
    private static readonly Regex Hostname = new(@"\A[a-z0-9._-]+\z", RegexOptions.CultureInvariant);
    private static readonly Regex Ipv6 = new(@"\A\[[0-9a-f:.]+\]\z", RegexOptions.CultureInvariant);
    private static readonly Regex SchemeShape = new(@"\A[a-z][a-z0-9+.-]{0,31}\z", RegexOptions.CultureInvariant);

    /// <summary>Resolves the reported base URL of <paramref name="request"/>.</summary>
    /// <param name="request">The request.</param>
    /// <param name="trustProxyHeaders">Whether <c>X-Forwarded-*</c> headers are read at all.</param>
    /// <returns>The fields that resolved.</returns>
    public static ReportedBaseUrl Resolve(InboundRequest request, bool trustProxyHeaders = true)
    {
        ArgumentNullException.ThrowIfNull(request);
        var forwardedScheme = trustProxyHeaders ? CleanScheme(LastHop(request.Header("X-Forwarded-Proto"))) : null;
        var (forwardedHostPart, forwardedAuthorityPort) = trustProxyHeaders
            ? SplitAuthority(LastHop(request.Header("X-Forwarded-Host")))
            : (null, null);
        var forwardedHost = CleanHost(forwardedHostPart);
        var forwardedPort = ValidPort(trustProxyHeaders ? LastHop(request.Header("X-Forwarded-Port")) : null);

        var proxied = forwardedScheme is not null || forwardedPort is not null;
        var scheme = forwardedScheme ?? (proxied ? null : CleanScheme(request.Scheme));

        string? host;
        string? authorityPort;
        if (forwardedHost is not null)
        {
            host = forwardedHost;
            authorityPort = forwardedAuthorityPort;
        }
        else
        {
            var (hostPart, port) = SplitAuthority(HostAuthority(request));
            host = CleanHost(hostPart);
            authorityPort = port;
        }

        int? resolvedPort = null;
        if (scheme is not null)
        {
            var source = forwardedPort?.ToString(CultureInfo.InvariantCulture)
                ?? NonEmpty(authorityPort)
                ?? (proxied ? null : request.ServerPort?.ToString(CultureInfo.InvariantCulture));
            resolvedPort = CleanPort(source, scheme);
        }

        return new ReportedBaseUrl(scheme, host, resolvedPort);
    }

    /// <summary>
    /// The hostname alone, for the authorize call's <c>target_hostname</c>: the <c>Host</c> header (else the
    /// server name) only, never the forwarded chain, whatever the proxy setting.
    /// </summary>
    /// <param name="request">The request, or <c>null</c>.</param>
    /// <returns>The hostname, or <c>null</c>.</returns>
    public static string? HostnameOf(InboundRequest? request)
    {
        if (request is null)
        {
            return null;
        }

        var (hostPart, _) = SplitAuthority(HostAuthority(request));
        return CleanHost(hostPart);
    }

    private static string? NonEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static string? LastHop(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var hops = value.Split(',').Select(h => h.Trim()).Where(h => h.Length > 0).ToList();
        return hops.Count > 0 ? hops[^1] : null;
    }

    // An empty Host header says nothing about which host was meant: fall through to the server name.
    private static string? HostAuthority(InboundRequest request) => NonEmpty(request.Header("Host")) ?? request.ServerName;

    private static (string? Host, string? Port) SplitAuthority(string? value)
    {
        if (value is null)
        {
            return (null, null);
        }

        var authority = value.Trim();
        if (authority.StartsWith('['))
        {
            var close = authority.IndexOf(']');
            if (close < 0)
            {
                return (null, null);
            }

            var rest = authority[(close + 1)..];
            return (authority[..(close + 1)], rest.StartsWith(':') ? rest[1..] : null);
        }

        if (authority.Count(c => c == ':') == 1)
        {
            var colon = authority.IndexOf(':');
            return (authority[..colon], authority[(colon + 1)..]);
        }

        return (authority, null);
    }

    private static string? CleanScheme(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var scheme = value.Trim().ToLowerInvariant();
        if (scheme.EndsWith(':'))
        {
            scheme = scheme[..^1];
        }

        return SchemeShape.IsMatch(scheme) ? scheme : null;
    }

    private static string? CleanHost(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var host = value.Trim().ToLowerInvariant();
        if (host.Length == 0 || !(Hostname.IsMatch(host) || Ipv6.IsMatch(host)))
        {
            return null;
        }

        return Encoding.UTF8.GetByteCount(host) > MaxHostBytes ? null : host;
    }

    private static int? ValidPort(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var raw = value.Trim();
        if (raw.Length == 0 || raw.Length > 9 || !raw.All(char.IsAsciiDigit))
        {
            return null;
        }

        var port = int.Parse(raw, CultureInfo.InvariantCulture);
        return port is < 1 or > 65535 ? null : port;
    }

    private static int? CleanPort(string? value, string scheme)
    {
        var port = ValidPort(value);
        if (port is null)
        {
            return null;
        }

        return (scheme == "http" && port == 80) || (scheme == "https" && port == 443) ? null : port;
    }
}
