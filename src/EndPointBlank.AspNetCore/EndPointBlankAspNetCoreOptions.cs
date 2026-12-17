namespace EndPointBlank.AspNetCore;

/// <summary>Settings of the ASP.NET Core integration (the runtime's own settings are <see cref="EndPointBlankOptions"/>).</summary>
public sealed class EndPointBlankAspNetCoreOptions
{
    /// <summary>Whether request bodies are read into the request record (default <c>true</c>). The body is buffered and rewound for the application.</summary>
    public bool CaptureRequestBody { get; set; } = true;

    /// <summary>
    /// The longest request body that is reported (default 1 MiB). A longer body is reported as <c>null</c>
    /// rather than cut off, because a partial document cannot be masked reliably.
    /// </summary>
    public int MaxRequestBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// A request body longer than this many UTF-8 bytes is pruned before it is reported: JSON with the fast
    /// JSON truncator, XML with the XML truncator, anything else as a string (default 10 000). Pruning always
    /// runs after masking, on the masked body, so masking rules see the whole body.
    /// </summary>
    public int ReportedBodyLimit { get; set; } = 10_000;

    /// <summary>
    /// Whether response bodies are captured into the response record (default <c>false</c>, which reports
    /// no body, as the Python WSGI middleware does). See <see cref="MaxResponseBodyBytes"/>.
    /// </summary>
    public bool CaptureResponseBody { get; set; }

    /// <summary>
    /// The longest response body that is reported (default 64 KiB). A longer body is reported as <c>null</c>
    /// rather than cut, because a partial document cannot be masked reliably. Masking runs on the whole body;
    /// the record then keeps the first 1024 characters of the masked text. Only text bodies (<c>text/*</c>,
    /// JSON, XML, form data) without a <c>Content-Encoding</c> are reported.
    /// </summary>
    public int MaxResponseBodyBytes { get; set; } = 64 * 1024;

    /// <summary>Whether the route table is registered with EndPointBlank once the application has started (default <c>true</c>).</summary>
    public bool RegisterEndpointsOnStartup { get; set; } = true;
}
