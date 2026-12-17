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
    /// no body, as the Python WSGI middleware does). At most <see cref="MaxResponseBodyBytes"/> are kept.
    /// </summary>
    public bool CaptureResponseBody { get; set; }

    /// <summary>The most response-body bytes captured (default 4096; the record keeps 1024 characters).</summary>
    public int MaxResponseBodyBytes { get; set; } = 4096;

    /// <summary>Whether the route table is registered with EndPointBlank once the application has started (default <c>true</c>).</summary>
    public bool RegisterEndpointsOnStartup { get; set; } = true;
}
