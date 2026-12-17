using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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
/// status is what the response row records. Nor is a client disconnect (an <see cref="OperationCanceledException"/>
/// or <see cref="IOException"/> once <see cref="HttpContext.RequestAborted"/> has fired) reported as an error.
/// </remarks>
public sealed class ReportInteractionMiddleware
{
    internal const string ReportedKey = "EndPointBlank.ReportedException";

    /// <summary>The <see cref="HttpContext.Items"/> key holding the request's state once this middleware reported it.</summary>
    internal const string InteractionKey = "EndPointBlank.Interaction";

    /// <summary>
    /// The status a response row records when the client went away before the response was sent ("Client Closed
    /// Request", as nginx and Kestrel's own logs name it): the status the application set never reached anyone.
    /// </summary>
    public const int ClientClosedRequest = 499;

    private readonly RequestDelegate _next;
    private readonly EndPointBlankRuntime _runtime;
    private readonly EndPointBlankAspNetCoreOptions _options;
    private readonly ILogger _logger;

    /// <summary>Creates the middleware.</summary>
    /// <param name="next">The rest of the pipeline.</param>
    /// <param name="runtime">The runtime.</param>
    /// <param name="options">The integration's settings.</param>
    /// <param name="logger">Where the middleware logs its own failures; nothing by default.</param>
    public ReportInteractionMiddleware(
        RequestDelegate next,
        EndPointBlankRuntime runtime,
        IOptions<EndPointBlankAspNetCoreOptions> options,
        ILogger<ReportInteractionMiddleware>? logger = null)
    {
        _next = next;
        _runtime = runtime;
        _options = options.Value;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <summary>Handles one request.</summary>
    /// <param name="context">The request.</param>
    /// <returns>A task that completes when the request is done.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Items.TryGetValue(InteractionKey, out var first) && first is RequestState original)
        {
            // The same request run through the pipeline again (UseExceptionHandler("/path"),
            // UseStatusCodePagesWithReExecute): it was already reported once.
            await ReexecuteAsync(context, original).ConfigureAwait(false);
            return;
        }

        string? body = null;
        var abortedDuringUpload = false;
        if (_options.CaptureRequestBody)
        {
            try
            {
                // The whole body is kept: masking runs on it before ReportedBodyLimit prunes it. Not cancelled
                // through RequestAborted: a read Kestrel cancels through the token leaves its body reader marked
                // as reading, and the handler's own read would then fail ("Reading is already in progress"). On
                // a client abort Kestrel fails the read itself, with an IOException.
                body = await HttpContextRequests.ReadBodyAsync(context, _options.MaxRequestBodyBytes, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Request reporting must never fail the request: a body that cannot be captured is not reported.
                body = null;
                abortedDuringUpload = IsClientAbort(context, ex);
                RewindRequestBody(context);
            }
        }

        using var scope = RequestStore.Begin(context.ToInboundRequest(body, _options.ReportedBodyLimit));
        var state = RequestStore.Current!;
        context.Items[InteractionKey] = state;
        state.RoutePattern = context.RoutePattern();
        context.Response.OnStarting(() =>
        {
            ApplyDeprecationHeaders(context, state);
            return Task.CompletedTask;
        });

        // Not cancelled by a client abort: an upload the client gives up on is still recorded, with its response
        // row below (a cancelled send would escape before the finally that writes it).
        await _runtime.Requests.WriteAsync(CancellationToken.None).ConfigureAwait(false);

        CapturingStream? capture = null;
        var originalBody = context.Response.Body;
        if (_options.CaptureResponseBody)
        {
            capture = new CapturingStream(originalBody, _options.MaxResponseBodyBytes);
            context.Response.Body = capture;
        }

        int? status = null;
        var aborted = false;
        try
        {
            if (abortedDuringUpload)
            {
                // The client gave up on the upload: nobody is there to run the handler for.
                aborted = true;
                return;
            }

            if (await RefusedAsync(context).ConfigureAwait(false))
            {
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
        catch (Exception ex) when (IsClientAbort(context, ex))
        {
            // The client went away: not an application error, and not a 500 the application produced.
            aborted = true;
            throw;
        }
        catch (Exception ex)
        {
            status = 500;
            await ReportOnceAsync(context, _runtime, ex).ConfigureAwait(false);
            throw;
        }
        finally
        {
            await FinishAsync(context, state, capture, originalBody, status, aborted).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Enforces the matched endpoint's EndPointBlank check. Answers <c>true</c> when the request was refused (and
    /// the refusal written).
    /// </summary>
    private static async Task<bool> RefusedAsync(HttpContext context)
    {
        if (context.GetEndpoint() is not { } endpoint
            || endpoint.Metadata.GetMetadata<IEndPointBlankCheckMetadata>() is not { } required)
        {
            return false;
        }

        if (IsCorsPreflight(context, endpoint))
        {
            if (endpoint.Metadata.GetMetadata<EndPointBlankDelegateEnforced>() is not null)
            {
                // Routing already selected the endpoint that checks before its handler runs.
                return false;
            }

            // The CORS middleware (wherever it sits) answers a preflight it has a policy for without
            // running the endpoint. Anything else falls through to the endpoint, so the endpoint is
            // swapped for one that checks first: the protected handler never runs unchecked.
            context.SetEndpoint(CheckedEndpoint(endpoint, required.Check));
            return false;
        }

        if (await EndPointBlankGate.CheckAsync(context, required.Check).ConfigureAwait(false) is { } refusal)
        {
            await EndPointBlankGate.WriteRefusalAsync(context, refusal).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    /// <summary>
    /// A re-execution of a request this middleware already reported: no second request or response row, the
    /// same correlation id for anything the re-executed handler logs or throws, and the re-executed endpoint's own
    /// EndPointBlank check (the first endpoint's answer does not cover it).
    /// </summary>
    private async Task ReexecuteAsync(HttpContext context, RequestState original)
    {
        using var scope = RequestStore.Resume(original);
        RequestStore.Current!.RoutePattern = context.RoutePattern() ?? original.RoutePattern;
        EndPointBlankGate.Forget(context);
        try
        {
            if (await RefusedAsync(context).ConfigureAwait(false))
            {
                return;
            }

            await _next(context).ConfigureAwait(false);
        }
        catch (UnauthorizedException refusal)
        {
            if (!context.Response.HasStarted)
            {
                context.Response.Clear();
                await EndPointBlankGate.WriteRefusalAsync(context, refusal).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            await ReportOnceAsync(context, _runtime, ex).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// A CORS preflight matched to an endpoint with CORS metadata. It carries no credentials, so checking it up front
    /// would refuse a preflight the CORS middleware is about to answer. It is not trusted to stay out of the
    /// endpoint, though: when no CORS policy resolves (a misspelt <c>RequireCors</c> name, <c>[EnableCors]</c>
    /// with no default policy, no <c>UseCors()</c>), ASP.NET Core passes it on to the endpoint, so the middleware
    /// replaces the endpoint with <see cref="CheckedEndpoint"/> first.
    /// </summary>
    internal static bool IsCorsPreflight(HttpContext context, Endpoint endpoint) =>
        HttpMethods.IsOptions(context.Request.Method)
        && context.Request.Headers.ContainsKey("Origin")
        && context.Request.Headers.ContainsKey("Access-Control-Request-Method")
        && endpoint.Metadata.GetMetadata<ICorsMetadata>() is not null;

    /// <summary>
    /// <paramref name="endpoint"/> with the same metadata (so <c>UseCors()</c> still finds its policy) and route
    /// pattern, whose handler runs the EndPointBlank check first and writes the refusal instead of running
    /// the original handler when the check fails.
    /// </summary>
    internal static Endpoint CheckedEndpoint(Endpoint endpoint, EndPointBlankCheck check, params object[] extraMetadata)
    {
        var inner = endpoint.RequestDelegate;
        RequestDelegate guarded = async context =>
        {
            if (await EndPointBlankGate.CheckAsync(context, check).ConfigureAwait(false) is { } refusal)
            {
                await EndPointBlankGate.WriteRefusalAsync(context, refusal).ConfigureAwait(false);
                return;
            }

            if (inner is not null)
            {
                await inner(context).ConfigureAwait(false);
            }
        };

        var metadata = extraMetadata.Length == 0 ? endpoint.Metadata : new EndpointMetadataCollection(endpoint.Metadata.Concat(extraMetadata));
        return endpoint is RouteEndpoint route
            ? new RouteEndpoint(guarded, route.RoutePattern, route.Order, metadata, route.DisplayName)
            : new Endpoint(guarded, metadata, endpoint.DisplayName);
    }

    /// <summary>Puts a partly captured request body back at its start, when the buffered stream allows it.</summary>
    private void RewindRequestBody(HttpContext context)
    {
        try
        {
            if (context.Request.Body.CanSeek)
            {
                context.Request.Body.Position = 0;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Rewinding the request body after a failed capture failed");
        }
    }

    /// <summary>Whether <paramref name="exception"/> is the request being aborted by the client rather than a failure.</summary>
    internal static bool IsClientAbort(HttpContext context, Exception exception) =>
        exception is OperationCanceledException or IOException && context.RequestAborted.IsCancellationRequested;

    /// <summary>
    /// Restores the response stream and writes the response row. Runs in the request's <c>finally</c>, so it
    /// never throws: an exception here would replace the one in flight and drop the row.
    /// </summary>
    private async Task FinishAsync(HttpContext context, RequestState state, CapturingStream? capture, Stream originalBody, int? status, bool aborted)
    {
        try
        {
            // Gone before the response started: whatever status the application set, nobody received it.
            var undelivered = aborted || (context.RequestAborted.IsCancellationRequested && !context.Response.HasStarted);
            if (capture is not null)
            {
                try
                {
                    if (status != 500 && !aborted)
                    {
                        // Writes through BodyWriter sit in the pipe over the capturing stream until flushed;
                        // restoring the original stream first would drop them. Not cancellable: the row and
                        // the stream restore below must happen whatever the client does.
                        await context.Response.BodyWriter.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Flushing the captured response body failed");
                }
                finally
                {
                    context.Response.Body = originalBody;
                }
            }

            state.RoutePattern ??= context.RoutePattern();
            if (!context.Response.HasStarted)
            {
                ApplyDeprecationHeaders(context, state);
            }

            status ??= undelivered ? ClientClosedRequest : context.Response.StatusCode;
            var headers = context.Response.Headers.Select(h => new KeyValuePair<string, string>(h.Key, h.Value.ToString())).ToList();
            await _runtime.Responses.WriteAsync(status, headers, ReportableBody(context.Response, capture), cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError("Reporting the response to EndPointBlank failed unexpectedly ({Type})", ex.GetType().Name);
        }
    }

    /// <summary>Reports <paramref name="exception"/> unless this request already reported that same exception.</summary>
    internal static async Task ReportOnceAsync(HttpContext context, EndPointBlankRuntime runtime, Exception exception)
    {
        if (exception is UnauthorizedException || IsClientAbort(context, exception) || ReferenceEquals(context.Items[ReportedKey], exception))
        {
            return;
        }

        context.Items[ReportedKey] = exception;
        await runtime.Errors.ReportAsync(exception, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// The captured response body as text, or <c>null</c> when it is not reportable: nothing was captured, the
    /// body outgrew the capture (a cut-off document cannot be masked reliably), it is compressed, or it
    /// declares a content type that is not text.
    /// </summary>
    internal static string? ReportableBody(HttpResponse response, CapturingStream? capture)
    {
        if (capture is null || capture.Overflowed)
        {
            return null;
        }

        var encoding = response.Headers.ContentEncoding.ToString();
        if (encoding.Length > 0 && !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return IsText(response.ContentType) ? capture.Captured() : null;
    }

    internal static bool IsText(string? contentType)
    {
        if (string.IsNullOrEmpty(contentType))
        {
            // Undeclared: reported as text, as before; masking still runs on it.
            return true;
        }

        var type = contentType.Split(';', 2)[0].Trim().ToLowerInvariant();
        return type.StartsWith("text/", StringComparison.Ordinal)
            || type.EndsWith("/json", StringComparison.Ordinal)
            || type.EndsWith("+json", StringComparison.Ordinal)
            || type.EndsWith("/xml", StringComparison.Ordinal)
            || type.EndsWith("+xml", StringComparison.Ordinal)
            || type is "application/javascript" or "application/x-www-form-urlencoded" or "application/graphql";
    }

    private static void ApplyDeprecationHeaders(HttpContext context, RequestState state)
    {
        var headers = context.Response.Headers;
        DeprecationHeaders.Apply(state.Deprecation, name => headers.ContainsKey(name), (name, value) => headers[name] = value);
    }

    internal sealed class CapturingStream : Stream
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

        /// <summary>Whether the body was longer than the capture limit, so <see cref="Captured"/> holds only its start.</summary>
        public bool Overflowed { get; private set; }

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
            if (bytes.Length > room)
            {
                Overflowed = true;
            }

            if (room > 0)
            {
                _copy.Write(bytes[..Math.Min(room, bytes.Length)]);
            }
        }
    }
}
