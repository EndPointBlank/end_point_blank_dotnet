using System.Buffers;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace EndPointBlank.AspNetCore;

/// <summary>Builds the SDK's framework-neutral request view from an <see cref="HttpContext"/>.</summary>
public static class HttpContextRequests
{
    private const int InitialBuffer = 16 * 1024;
    private const int ChunkSize = 16 * 1024;

    /// <summary>The <see cref="InboundRequest"/> for <paramref name="context"/>.</summary>
    /// <param name="context">The context.</param>
    /// <param name="body">The request body text, if it was read.</param>
    /// <returns>The request view.</returns>
    public static InboundRequest ToInboundRequest(this HttpContext context, string? body = null) => ToInboundRequest(context, body, null);

    /// <summary>The <see cref="InboundRequest"/> for <paramref name="context"/>.</summary>
    /// <param name="context">The context.</param>
    /// <param name="body">The request body text, if it was read.</param>
    /// <param name="reportedBodyLimit">See <see cref="InboundRequest.ReportedBodyLimit"/>.</param>
    /// <returns>The request view.</returns>
    internal static InboundRequest ToInboundRequest(this HttpContext context, string? body, int? reportedBodyLimit)
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = context.Request;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in request.Headers)
        {
            headers[name] = string.Join(", ", values.Where(v => v is not null));
        }

        var port = context.Connection.LocalPort;
        // Path without PathBase, as Python reports PATH_INFO without SCRIPT_NAME: the same request reports the same
        // path (and the same /vN/ version) however the application is mounted.
        return new InboundRequest(request.Method, request.Path.HasValue ? request.Path.Value! : "/", headers)
        {
            QueryString = request.QueryString.HasValue ? request.QueryString.Value!.TrimStart('?') : null,
            Scheme = request.Scheme,
            ServerPort = port > 0 ? port : null,
            RemoteAddress = context.Connection.RemoteIpAddress?.ToString(),
            Body = body,
            ReportedBodyLimit = reportedBodyLimit,
        };
    }

    /// <summary>
    /// The matched route pattern, normalized (<c>/students/{id}</c>), or <c>null</c> when no route matched. A
    /// conventionally routed MVC action answers its own route (<c>/Home/Index/{id}</c>), not the shared template.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <returns>The pattern.</returns>
    public static string? RoutePattern(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.GetEndpoint() is RouteEndpoint endpoint ? RouteEndpointPatterns.Pattern(endpoint) : null;
    }

    /// <summary>
    /// Reads the request body for the request record, leaving the stream rewound for the application. The
    /// declared <c>Content-Length</c> only sizes the first buffer and is never trusted beyond that. A body longer
    /// than <paramref name="maxBytes"/> answers <c>null</c>: a cut-off document cannot be masked reliably, so it
    /// is not reported at all.
    /// </summary>
    internal static async Task<string?> ReadBodyAsync(HttpContext context, int maxBytes, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var declared = request.ContentLength;
        if (maxBytes <= 0 || declared <= 0 || (declared is null && !request.Headers.ContainsKey("Transfer-Encoding")))
        {
            return null;
        }

        request.EnableBuffering();
        using var copy = new MemoryStream((int)Math.Min(Math.Min(declared ?? InitialBuffer, InitialBuffer), maxBytes));
        var chunk = ArrayPool<byte>.Shared.Rent(ChunkSize);
        try
        {
            // One byte past the limit is enough to know the body is too long to report.
            while (copy.Length <= maxBytes)
            {
                var want = (int)Math.Min(chunk.Length, maxBytes + 1L - copy.Length);
                var n = await request.Body.ReadAsync(chunk.AsMemory(0, want), cancellationToken).ConfigureAwait(false);
                if (n == 0)
                {
                    break;
                }

                copy.Write(chunk, 0, n);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }

        request.Body.Position = 0;
        return copy.Length == 0 || copy.Length > maxBytes ? null : Encoding.UTF8.GetString(copy.GetBuffer(), 0, (int)copy.Length);
    }
}
