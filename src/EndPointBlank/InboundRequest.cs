namespace EndPointBlank;

/// <summary>
/// A framework-neutral view of one incoming HTTP request: what the version finder, the base-URL
/// resolver, the authorize call and the request writer read. The ASP.NET Core integration builds one
/// from <c>HttpContext</c>; build one yourself to use the SDK from another host.
/// </summary>
public sealed class InboundRequest
{
    /// <summary>Creates a request view.</summary>
    /// <param name="method">The HTTP method, e.g. <c>GET</c>.</param>
    /// <param name="path">The concrete request path, e.g. <c>/students/42</c>.</param>
    /// <param name="headers">The request headers; looked up case-insensitively. Repeated headers joined with <c>", "</c>.</param>
    public InboundRequest(string method, string path, IReadOnlyDictionary<string, string>? headers = null)
    {
        Method = method ?? string.Empty;
        Path = path ?? string.Empty;
        Headers = headers is null
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The HTTP method.</summary>
    public string Method { get; }

    /// <summary>The concrete request path.</summary>
    public string Path { get; }

    /// <summary>The query string without its leading <c>?</c>, or <c>null</c>.</summary>
    public string? QueryString { get; init; }

    /// <summary>The scheme of the connection (<c>http</c> or <c>https</c>), before any forwarded header.</summary>
    public string? Scheme { get; init; }

    /// <summary>A server-side name for this host, used when the request carries no <c>Host</c> header.</summary>
    public string? ServerName { get; init; }

    /// <summary>The local port the connection arrived on.</summary>
    public int? ServerPort { get; init; }

    /// <summary>The connection's remote address.</summary>
    public string? RemoteAddress { get; init; }

    /// <summary>
    /// The request body as text, when it was read; otherwise <c>null</c>. Pass the whole body: masking rules
    /// parse it as JSON, and a cut-off document cannot be masked by path.
    /// </summary>
    public string? Body { get; init; }

    /// <summary>
    /// When set, the reported body is pruned to this many UTF-8 bytes (JSON with the fast JSON truncator,
    /// XML with the XML truncator, anything else as a string), always <em>after</em> masking has run on the
    /// whole body. <c>null</c> (the default) reports the body unpruned, as the Python SDK does.
    /// </summary>
    public int? ReportedBodyLimit { get; init; }

    /// <summary>The request headers (case-insensitive).</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    /// <summary>One header's value, or <c>null</c>.</summary>
    /// <param name="name">The header name, in any letter case.</param>
    /// <returns>The value, or <c>null</c> when absent.</returns>
    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
}
