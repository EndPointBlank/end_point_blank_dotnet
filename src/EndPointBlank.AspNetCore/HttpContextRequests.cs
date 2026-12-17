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
    public static InboundRequest ToInboundRequest(this HttpContext context, string? body = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = context.Request;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in request.Headers)
        {
            headers[name] = string.Join(", ", values.Where(v => v is not null));
        }

        var port = context.Connection.LocalPort;
        return new InboundRequest(request.Method, (request.PathBase + request.Path).Value ?? "/", headers)
        {
            QueryString = request.QueryString.HasValue ? request.QueryString.Value!.TrimStart('?') : null,
            Scheme = request.Scheme,
            ServerPort = port > 0 ? port : null,
            RemoteAddress = context.Connection.RemoteIpAddress?.ToString(),
            Body = body,
        };
    }

    /// <summary>
    /// The matched route pattern, normalized (<c>/students/{id}</c>), or <c>null</c> when no route matched.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <returns>The pattern.</returns>
    public static string? RoutePattern(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.GetEndpoint() is RouteEndpoint { RoutePattern.RawText: { } raw } ? RoutePatterns.Normalize(raw) : null;
    }

    /// <summary>
    /// Reads the request body for the request record, leaving the stream rewound for the application. At most
    /// <paramref name="maxBytes"/> bytes are read; the declared <c>Content-Length</c> only sizes the first buffer
    /// and is never trusted beyond that.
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
            while (copy.Length < maxBytes)
            {
                var want = (int)Math.Min(chunk.Length, maxBytes - copy.Length);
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
        return copy.Length == 0 ? null : Encoding.UTF8.GetString(copy.GetBuffer(), 0, (int)copy.Length);
    }
}
