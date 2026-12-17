using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using EndPointBlank.Internal;
using EndPointBlank.Masking;
using EndPointBlank.Truncation;
using Microsoft.Extensions.Logging;

namespace EndPointBlank.Reporting;

/// <summary>Log levels as EndPointBlank names them.</summary>
public static class LogLevels
{
    /// <summary><c>info</c>.</summary>
    public const string Info = "info";

    /// <summary><c>warn</c>.</summary>
    public const string Warn = "warn";

    /// <summary><c>error</c>.</summary>
    public const string Error = "error";

    /// <summary><c>fatal</c>.</summary>
    public const string Fatal = "fatal";
}

/// <summary>Base of the four reporters: never throws into the application; failures are logged.</summary>
public abstract class ReporterBase
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MaskingRule, object> CheckedRules = new();
    private static readonly object CheckedMarker = new();

    private protected ReporterBase(Func<EndPointBlankOptions> options, ReportSender sender, ILogger logger, TimeProvider time)
    {
        Options = options;
        Sender = sender;
        Logger = logger;
        Time = time;
    }

    private protected Func<EndPointBlankOptions> Options { get; }

    private protected ReportSender Sender { get; }

    private protected ILogger Logger { get; }

    private protected TimeProvider Time { get; }

    private protected string Now() => Time.GetUtcNow().ToString("o", CultureInfo.InvariantCulture);

    private protected async Task SafeSendAsync(string what, ReportStream stream, Func<JsonObject?> build, CancellationToken cancellationToken)
    {
        try
        {
            var payload = build();
            if (payload is not null)
            {
                await Sender.SendAsync(stream, payload, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            IntakeHttp.LogUnsent(Logger, what, ex);
        }
    }

    private protected JsonObject Mask(JsonObject payload, string recordType)
    {
        var options = Options();
        WarnAboutUnusableRules(options.MaskingRules);
        return MaskingEngine.Apply(payload, recordType, options.MaskingRules, options.MaskHook);
    }

    /// <summary>An unusable rule is a silent no-op in the engine (as in Python); say so once per rule instance.</summary>
    private void WarnAboutUnusableRules(IReadOnlyList<MaskingRule> rules)
    {
        foreach (var rule in rules)
        {
            if (rule is null || CheckedRules.TryGetValue(rule, out _))
            {
                continue;
            }

            CheckedRules.AddOrUpdate(rule, CheckedMarker);
            if (rule.Enabled && MaskingEngine.Problem(rule) is { } problem)
            {
                Logger.LogWarning("EndPointBlank masking rule for {Target} masks nothing: {Problem}", rule.Target, problem);
            }
        }
    }

    private protected static JsonObject DataNode(IReadOnlyDictionary<string, object?>? data)
    {
        if (data is null)
        {
            return new JsonObject();
        }

        try
        {
            return JsonSerializer.SerializeToNode(data) as JsonObject ?? new JsonObject();
        }
        catch (Exception ex) when (ex is NotSupportedException or JsonException or InvalidOperationException)
        {
            return new JsonObject { ["unserializable"] = ex.GetType().Name };
        }
    }

    private protected static JsonObject HeadersNode(IEnumerable<KeyValuePair<string, string>>? headers)
    {
        var node = new JsonObject();
        foreach (var (name, value) in SensitiveHeaders.Without(headers))
        {
            node[name] = value;
        }

        return node;
    }
}

/// <summary>Sends the current request's record to <c>/api/application_requests</c>.</summary>
public sealed class RequestReporter : ReporterBase
{
    internal RequestReporter(Func<EndPointBlankOptions> options, ReportSender sender, ILogger logger, TimeProvider time)
        : base(options, sender, logger, time)
    {
    }

    /// <summary>
    /// Builds and sends the record for the request in <see cref="RequestStore"/>: credentials and cookies
    /// (<see cref="SensitiveHeaders"/>) are dropped, then masking runs on the whole body, then the body is
    /// pruned to <see cref="InboundRequest.ReportedBodyLimit"/> if one is set. A no-op outside a request.
    /// </summary>
    /// <param name="cancellationToken">Cancels a direct send.</param>
    /// <returns>A task that completes when the record was sent or queued.</returns>
    public Task WriteAsync(CancellationToken cancellationToken = default) =>
        SafeSendAsync("RequestWriter write", ReportStream.Requests, Build, cancellationToken);

    private JsonObject? Build()
    {
        var state = RequestStore.Current;
        if (state is null)
        {
            return null;
        }

        var options = Options();
        var request = state.Request;
        var payload = new JsonObject
        {
            ["app_name"] = options.AppName,
            ["env"] = options.Environment,
            ["uuid"] = state.Uuid,
            ["headers"] = HeadersNode(request.Headers),
            ["path"] = request.Path,
            ["http_method"] = request.Method,
            ["endpoint_version"] = VersionFinder.Find(request, options),
            ["request"] = request.Body,
            ["sent_at"] = Now(),
        };

        var baseUrl = BaseUrlResolver.Resolve(request, options.TrustProxyHeaders);
        if (baseUrl.Scheme is not null)
        {
            payload["scheme"] = baseUrl.Scheme;
        }

        if (baseUrl.Host is not null)
        {
            payload["host"] = baseUrl.Host;
        }

        if (baseUrl.Port is not null)
        {
            payload["port"] = baseUrl.Port;
        }

        // Masking sees the whole body; only the masked result is pruned, so no rule is ever bypassed.
        var masked = Mask(payload, "request");
        if (request.ReportedBodyLimit is { } limit
            && masked.TryGetPropertyValue("request", out var reported)
            && reported is not null)
        {
            if (reported is JsonValue text && text.TryGetValue<string>(out var maskedBody))
            {
                masked["request"] = BodyTruncator.Truncate(maskedBody, request.Header("Content-Type"), limit);
            }
            else if (System.Text.Encoding.UTF8.GetByteCount(reported.ToJsonString()) > limit)
            {
                // A MaskHook may hand the body back already parsed: it is bounded all the same, and stays JSON.
                // A limit too small for any JSON (under 4 bytes, "null") leaves nothing to parse: no body.
                var pruned = FastJsonTruncator.Truncate(reported, limit);
                masked["request"] = pruned.Length == 0 ? null : JsonNode.Parse(pruned);
            }
        }

        return masked;
    }
}

/// <summary>Sends response records to <c>/api/application_responses</c>.</summary>
public sealed class ResponseReporter : ReporterBase
{
    internal const int BodyLimit = 1024;

    internal ResponseReporter(Func<EndPointBlankOptions> options, ReportSender sender, ILogger logger, TimeProvider time)
        : base(options, sender, logger, time)
    {
    }

    /// <summary>
    /// Sends the response record for the current request (<c>Set-Cookie</c> and the other sensitive headers
    /// dropped, then masking on the whole body, then the masked body cut to 1024 characters plus <c>"..."</c>).
    /// </summary>
    /// <param name="status">The response status.</param>
    /// <param name="headers">The response headers.</param>
    /// <param name="body">The response body, if captured.</param>
    /// <param name="data">Extra data.</param>
    /// <param name="cancellationToken">Cancels a direct send.</param>
    /// <returns>A task that completes when the record was sent or queued.</returns>
    public Task WriteAsync(
        int? status,
        IEnumerable<KeyValuePair<string, string>>? headers = null,
        string? body = null,
        IReadOnlyDictionary<string, object?>? data = null,
        CancellationToken cancellationToken = default) =>
        SafeSendAsync("ResponseWriter write", ReportStream.Responses, () => Build(status, headers, body, data), cancellationToken);

    private JsonObject Build(int? status, IEnumerable<KeyValuePair<string, string>>? headers, string? body, IReadOnlyDictionary<string, object?>? data)
    {
        var options = Options();
        var state = RequestStore.Current;
        var payload = new JsonObject
        {
            ["app_name"] = options.AppName,
            ["env"] = options.Environment,
            ["uuid"] = state?.Uuid,
            ["status"] = status,
            ["headers"] = HeadersNode(headers),
            ["body"] = body,
            ["sent_at"] = Now(),
            ["route"] = state?.RoutePattern,
            ["method"] = state?.Request.Method,
            ["data"] = DataNode(data),
            ["source_application_environment_id"] = state?.SourceApplicationEnvironmentId,
        };

        // Masking sees the whole body (a body cut first is no longer JSON, so path rules could not apply);
        // only the masked text is cut to BodyLimit characters.
        var masked = Mask(payload, "response");
        if (masked.TryGetPropertyValue("body", out var reported)
            && reported is JsonValue text
            && text.TryGetValue<string>(out var maskedBody)
            && maskedBody.Length > BodyLimit)
        {
            masked["body"] = maskedBody[..BodyLimit] + "...";
        }

        return masked;
    }
}

/// <summary>Sends application errors to <c>/api/application_errors</c>.</summary>
public sealed class ErrorReporter : ReporterBase
{
    internal ErrorReporter(Func<EndPointBlankOptions> options, ReportSender sender, ILogger logger, TimeProvider time)
        : base(options, sender, logger, time)
    {
    }

    /// <summary>
    /// Reports <paramref name="exception"/>: its message (maskable as <c>error_message</c>), its stack trace as
    /// an array of lines, and the current request's id, path, method and caller.
    /// </summary>
    /// <param name="exception">The exception.</param>
    /// <param name="cancellationToken">Cancels a direct send.</param>
    /// <returns>A task that completes when the report was sent or queued.</returns>
    public Task ReportAsync(Exception exception, CancellationToken cancellationToken = default) =>
        SafeSendAsync("ExceptionWriter write", ReportStream.Errors, () => Build(exception), cancellationToken);

    private JsonObject Build(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var options = Options();
        var state = RequestStore.Current;
        var lines = new JsonArray(Stacktrace(exception).Select(l => (JsonNode?)JsonValue.Create(l)).ToArray());
        var payload = new JsonObject
        {
            ["app_name"] = options.AppName,
            ["message"] = exception.Message,
            ["stacktrace"] = lines,
            ["sent_at"] = Now(),
            ["source_application_environment_id"] = state?.SourceApplicationEnvironmentId,
            // intake requires a uuid; outside a request one is minted.
            ["uuid"] = state?.Uuid ?? Guid.NewGuid().ToString(),
            ["stamped_path"] = state?.Request.Path,
            ["stamped_http_method"] = state?.Request.Method,
        };
        return Mask(payload, "error");
    }

    internal static IEnumerable<string> Stacktrace(Exception exception) =>
        exception.ToString().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0);
}

/// <summary>Sends structured log entries to <c>/api/application_logs</c>.</summary>
public sealed class LogReporter : ReporterBase
{
    internal LogReporter(Func<EndPointBlankOptions> options, ReportSender sender, ILogger logger, TimeProvider time)
        : base(options, sender, logger, time)
    {
    }

    /// <summary>Sends an <c>info</c> entry.</summary>
    /// <param name="message">The message.</param>
    /// <param name="data">Extra structured data.</param>
    /// <param name="cancellationToken">Cancels a direct send.</param>
    /// <returns>A task that completes when the entry was sent or queued.</returns>
    public Task InfoAsync(string message, IReadOnlyDictionary<string, object?>? data = null, CancellationToken cancellationToken = default) =>
        WriteAsync(message, LogLevels.Info, data, cancellationToken);

    /// <summary>Sends a <c>warn</c> entry.</summary>
    /// <param name="message">The message.</param>
    /// <param name="data">Extra structured data.</param>
    /// <param name="cancellationToken">Cancels a direct send.</param>
    /// <returns>A task that completes when the entry was sent or queued.</returns>
    public Task WarnAsync(string message, IReadOnlyDictionary<string, object?>? data = null, CancellationToken cancellationToken = default) =>
        WriteAsync(message, LogLevels.Warn, data, cancellationToken);

    /// <summary>Sends an <c>error</c> entry.</summary>
    /// <param name="message">The message.</param>
    /// <param name="data">Extra structured data.</param>
    /// <param name="cancellationToken">Cancels a direct send.</param>
    /// <returns>A task that completes when the entry was sent or queued.</returns>
    public Task ErrorAsync(string message, IReadOnlyDictionary<string, object?>? data = null, CancellationToken cancellationToken = default) =>
        WriteAsync(message, LogLevels.Error, data, cancellationToken);

    /// <summary>Sends a <c>fatal</c> entry.</summary>
    /// <param name="message">The message.</param>
    /// <param name="data">Extra structured data.</param>
    /// <param name="cancellationToken">Cancels a direct send.</param>
    /// <returns>A task that completes when the entry was sent or queued.</returns>
    public Task FatalAsync(string message, IReadOnlyDictionary<string, object?>? data = null, CancellationToken cancellationToken = default) =>
        WriteAsync(message, LogLevels.Fatal, data, cancellationToken);

    /// <summary>Sends an entry at <paramref name="level"/> (see <see cref="LogLevels"/>). Log entries are not masked.</summary>
    /// <param name="message">The message.</param>
    /// <param name="level">The level.</param>
    /// <param name="data">Extra structured data.</param>
    /// <param name="cancellationToken">Cancels a direct send.</param>
    /// <returns>A task that completes when the entry was sent or queued.</returns>
    public Task WriteAsync(string message, string level, IReadOnlyDictionary<string, object?>? data = null, CancellationToken cancellationToken = default) =>
        SafeSendAsync("LogWriter write", ReportStream.Logs, () => Build(message, level, data), cancellationToken);

    /// <summary>
    /// Builds the entry now (so it is stamped with the current request) and queues it for the bounded background
    /// workers, whatever the <see cref="LogMode"/>: at most <see cref="EndPointBlankOptions.WorkerCount"/> sends are
    /// in flight, and entries beyond the queue's capacity are dropped. Never throws.
    /// </summary>
    internal void Enqueue(string message, string level, IReadOnlyDictionary<string, object?>? data)
    {
        try
        {
            Sender.Enqueue(ReportStream.Logs, Build(message, level, data));
        }
        catch (Exception ex)
        {
            IntakeHttp.LogUnsent(Logger, "LogWriter write", ex);
        }
    }

    private JsonObject Build(string message, string level, IReadOnlyDictionary<string, object?>? data)
    {
        var options = Options();
        var state = RequestStore.Current;
        return new JsonObject
        {
            ["message"] = message,
            ["log_level"] = level,
            ["sent_at"] = Now(),
            ["app_name"] = options.AppName,
            ["uuid"] = state?.Uuid ?? Guid.NewGuid().ToString(),
            ["data"] = DataNode(data),
            ["source_application_environment_id"] = state?.SourceApplicationEnvironmentId,
            ["stamped_path"] = state?.Request.Path,
            ["stamped_http_method"] = state?.Request.Method,
        };
    }
}
