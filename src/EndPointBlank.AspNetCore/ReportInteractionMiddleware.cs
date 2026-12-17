using EndPointBlank.Truncation;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace EndPointBlank.AspNetCore;

/// <summary>
/// Reports every request and response to EndPointBlank and unhandled exceptions as application errors,
/// adds the <c>Deprecation</c>/<c>Sunset</c> headers an authorization carried back, and enforces
/// <see cref="EndPointBlankAuthorizedAttribute"/>/<see cref="EndPointBlankAuthenticatedAttribute"/> metadata on the
/// matched endpoint. Add it with <c>app.UseEndPointBlank()</c>.
/// </summary>
/// <remarks>
/// An <see cref="UnauthorizedException"/> is expected traffic: it is never reported as an error, and its
/// status is what the response row records.
/// </remarks>
public sealed class ReportInteractionMiddleware
{
    internal const string ReportedKey = "EndPointBlank.ReportedException";

    private readonly RequestDelegate _next;
    private readonly EndPointBlankRuntime _runtime;
    private readonly EndPointBlankAspNetCoreOptions _options;

    /// <summary>Creates the middleware.</summary>
    /// <param name="next">The rest of the pipeline.</param>
    /// <param name="runtime">The runtime.</param>
    /// <param name="options">The integration's settings.</param>
    public ReportInteractionMiddleware(RequestDelegate next, EndPointBlankRuntime runtime, IOptions<EndPointBlankAspNetCoreOptions> options)
    {
        _next = next;
        _runtime = runtime;
        _options = options.Value;
    }

    /// <summary>Handles one request.</summary>
    /// <param name="context">The request.</param>
    /// <returns>A task that completes when the request is done.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        string? body = null;
        if (_options.CaptureRequestBody)
        {
            try
            {
                body = BodyTruncator.Truncate(
                    await HttpContextRequests.ReadBodyAsync(context, _options.MaxRequestBodyBytes, context.RequestAborted).ConfigureAwait(false),
                    context.Request.ContentType,
                    _options.ReportedBodyLimit);
            }
            catch (Exception)
            {
                // Request reporting must never fail the request: a body that cannot be captured is not reported.
                body = null;
            }
        }

        using var scope = RequestStore.Begin(context.ToInboundRequest(body));
        var state = RequestStore.Current!;
        state.RoutePattern = context.RoutePattern();
        context.Response.OnStarting(() =>
        {
            ApplyDeprecationHeaders(context, state);
            return Task.CompletedTask;
        });

        await _runtime.Requests.WriteAsync(context.RequestAborted).ConfigureAwait(false);

        CapturingStream? capture = null;
        var originalBody = context.Response.Body;
        if (_options.CaptureResponseBody)
        {
            capture = new CapturingStream(originalBody, _options.MaxResponseBodyBytes);
            context.Response.Body = capture;
        }

        int? status = null;
        try
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<IEndPointBlankCheckMetadata>() is { } required
                && await EndPointBlankGate.CheckAsync(context, required.Check).ConfigureAwait(false) is { } refusal)
            {
                await EndPointBlankGate.WriteRefusalAsync(context, refusal).ConfigureAwait(false);
                return;
            }

            await _next(context).ConfigureAwait(false);
        }
        catch (UnauthorizedException refusal)
        {
            // A refusal is neither a crash nor an unknown; the status that produced it is right here.
            status = refusal.StatusCode;
            if (!context.Response.HasStarted)
            {
                context.Response.Clear();
                await EndPointBlankGate.WriteRefusalAsync(context, refusal).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            status = 500;
            await ReportOnceAsync(context, _runtime, ex).ConfigureAwait(false);
            throw;
        }
        finally
        {
            if (capture is not null)
            {
                if (status != 500)
                {
                    // Writes through BodyWriter sit in the pipe over the capturing stream until flushed;
                    // restoring the original stream first would drop them.
                    await context.Response.BodyWriter.FlushAsync(context.RequestAborted).ConfigureAwait(false);
                }

                context.Response.Body = originalBody;
            }

            state.RoutePattern ??= context.RoutePattern();
            if (!context.Response.HasStarted)
            {
                ApplyDeprecationHeaders(context, state);
            }

            status ??= context.Response.StatusCode;
            var headers = context.Response.Headers.Select(h => new KeyValuePair<string, string>(h.Key, h.Value.ToString())).ToList();
            await _runtime.Responses.WriteAsync(status, headers, capture?.Captured(), cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Reports <paramref name="exception"/> unless this request already reported that same exception.</summary>
    internal static async Task ReportOnceAsync(HttpContext context, EndPointBlankRuntime runtime, Exception exception)
    {
        if (exception is UnauthorizedException || ReferenceEquals(context.Items[ReportedKey], exception))
        {
            return;
        }

        context.Items[ReportedKey] = exception;
        await runtime.Errors.ReportAsync(exception, CancellationToken.None).ConfigureAwait(false);
    }

    private static void ApplyDeprecationHeaders(HttpContext context, RequestState state)
    {
        var headers = context.Response.Headers;
        DeprecationHeaders.Apply(state.Deprecation, name => headers.ContainsKey(name), (name, value) => headers[name] = value);
    }

    private sealed class CapturingStream : Stream
    {
        private readonly Stream _inner;
        private readonly MemoryStream _copy = new();
        private readonly int _max;

        public CapturingStream(Stream inner, int max)
        {
            _inner = inner;
            _max = max;
        }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public string? Captured() => _copy.Length == 0 ? null : System.Text.Encoding.UTF8.GetString(_copy.GetBuffer(), 0, (int)_copy.Length);

        public override void Flush() => _inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            Keep(buffer.AsSpan(offset, count));
            _inner.Write(buffer, offset, count);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Keep(buffer.Span);
            await _inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private void Keep(ReadOnlySpan<byte> bytes)
        {
            var room = _max - (int)_copy.Length;
            if (room > 0)
            {
                _copy.Write(bytes[..Math.Min(room, bytes.Length)]);
            }
        }
    }
}
