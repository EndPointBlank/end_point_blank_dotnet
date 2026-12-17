using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace EndPointBlank.AspNetCore;

/// <summary>Builds the SDK's framework-neutral request view from an <see cref="HttpContext"/>.</summary>
public static class HttpContextRequests
{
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
    /// Reads the request body for the request record, leaving the stream rewound for the application.
    /// </summary>
    internal static async Task<string?> ReadBodyAsync(HttpContext context, int maxBytes, CancellationToken cancellationToken)
    {
        var request = context.Request;
        if (request.ContentLength is 0 || (request.ContentLength is null && !request.Headers.ContainsKey("Transfer-Encoding")))
        {
            return null;
        }

        request.EnableBuffering();
        var buffer = new byte[Math.Min(maxBytes, (int?)request.ContentLength ?? maxBytes)];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await request.Body.ReadAsync(buffer.AsMemory(read), cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        request.Body.Position = 0;
        return read == 0 ? null : Encoding.UTF8.GetString(buffer, 0, read);
    }
}
