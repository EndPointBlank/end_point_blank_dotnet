using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EndPointBlank.Internal;
using Microsoft.Extensions.Logging;

namespace EndPointBlank.Management;

/// <summary>
/// Sends one management API request: headers, Idempotency-Key, retries and error mapping. The only
/// holder of the key.
/// </summary>
internal sealed class ManagementTransport : IDisposable
{
    internal const string ApiPrefix = "/api/v1";
    private const double BackoffBase = 0.5;
    private const double BackoffCap = 8.0;

    private const string ReplayUnavailableHint =
        " The first request with this Idempotency-Key succeeded, so it was not retried: read or list the resource to " +
        "see its current state (rotate the credential if its secret was lost); for a portal session, create a new one " +
        "with a new key.";

    private readonly string _key;
    private readonly HttpClient _client;
    private readonly ILogger _logger;

    public ManagementTransport(string key, string baseUrl, int maxRetries, TimeSpan maxRetryWait, TimeSpan timeout, HttpMessageHandler? handler, ILogger logger)
    {
        _key = key;
        BaseUrl = baseUrl;
        MaxRetries = maxRetries;
        MaxRetryWait = maxRetryWait;
        Timeout = timeout;
        _logger = logger;
        _client = handler is null
            ? new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(3), PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
            : new HttpClient(handler, disposeHandler: false);
        _client.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
    }

    public static string UserAgent => $"end-point-blank-dotnet/{EndPointBlankSdk.Version} (management; dotnet)";

    public string BaseUrl { get; }

    public int MaxRetries { get; }

    public TimeSpan MaxRetryWait { get; }

    public TimeSpan Timeout { get; }

    public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    public Func<string> NewIdempotencyKey { get; set; } = () => Guid.NewGuid().ToString();

    public async Task<JsonNode?> SendAsync(
        HttpMethod method,
        string path,
        IEnumerable<KeyValuePair<string, string?>>? query,
        JsonObject? body,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var url = BaseUrl + ApiPrefix + path + QueryString(query);
        string? key = null;
        if (method == HttpMethod.Post)
        {
            // Generated once, before the first attempt, so every retry presents the same key.
            key = idempotencyKey ?? NewIdempotencyKey();
            if (string.IsNullOrWhiteSpace(key) || Encoding.UTF8.GetByteCount(key) > 255)
            {
                throw new ArgumentException("idempotencyKey must be 1 to 255 bytes", nameof(idempotencyKey));
            }
        }

        var json = body?.ToJsonString();
        var attempt = 0;
        while (true)
        {
            using var request = new HttpRequestMessage(method, url);
            HttpResponseMessage? response = null;
            try
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _key);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                if (key is not null)
                {
                    request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
                }

                if (json is not null)
                {
                    request.Content = new StringContent(json, Encoding.UTF8);
                    request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                }

                using var attemptTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attemptTimeout.CancelAfter(Timeout);
                response = await _client.SendAsync(request, attemptTimeout.Token).ConfigureAwait(false);
                var text = await response.Content.ReadAsStringAsync(attemptTimeout.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                if (status is >= 200 and < 300)
                {
                    return ParseSuccess(status, text, method, path);
                }

                var error = Error(response, text, method, path);
                var delay = RetryDelay(method, error, attempt);
                if (delay is null)
                {
                    throw error;
                }

                _logger.LogWarning(
                    "EndPointBlank management API {Method} {Path} answered {Status} {Code}; retry {Attempt}/{Max} in {Delay:0.0}s",
                    method.Method, path, error.Status, error.Code, attempt + 1, MaxRetries, delay.Value.TotalSeconds);
                await Delay(delay.Value, cancellationToken).ConfigureAwait(false);
                attempt++;
            }
            catch (Exception ex) when (IntakeHttp.IsTransportError(ex, cancellationToken))
            {
                // Named by class only: an exception's text can quote a header, and the header here is the key.
                var error = new ManagementConnectionException(
                    $"The request did not complete ({ex.GetType().Name}).", ErrorCode.ConnectionError, method: method.Method, path: path);
                var delay = RetryAfterFailure(method) ? Backoff(attempt) : null;
                if (delay is null)
                {
                    throw error;
                }

                _logger.LogWarning(
                    "EndPointBlank management API {Method} {Path} did not complete ({Type}); retry {Attempt}/{Max} in {Delay:0.0}s",
                    method.Method, path, ex.GetType().Name, attempt + 1, MaxRetries, delay.Value.TotalSeconds);
                await Delay(delay.Value, cancellationToken).ConfigureAwait(false);
                attempt++;
            }
            catch (Exception ex) when (ex is not ManagementApiException and not OperationCanceledException and not ArgumentException)
            {
                // A bug no retry fixes (an invalid header or URI). Named by class only, as above.
                throw new ManagementApiException(
                    $"The request could not be sent ({ex.GetType().Name}).", ErrorCode.RequestError, method: method.Method, path: path);
            }
            finally
            {
                response?.Dispose();
            }
        }
    }

    public void Dispose() => _client.Dispose();

    public override string ToString() => $"ManagementTransport {{ BaseUrl = {BaseUrl}, Key = epb_mk_[REDACTED] }}";

    private static bool RetryAfterFailure(HttpMethod method) =>
        method == HttpMethod.Get || method == HttpMethod.Delete || method == HttpMethod.Post;

    private TimeSpan? Backoff(int attempt) =>
        attempt >= MaxRetries ? null : TimeSpan.FromSeconds(Math.Min(BackoffCap, BackoffBase * Math.Pow(2, attempt)));

    private TimeSpan? RetryDelay(HttpMethod method, ManagementApiException error, int attempt)
    {
        if (attempt >= MaxRetries)
        {
            return null;
        }

        if (error.Status == 429)
        {
            // Refused before anything ran, so even a PATCH is safe to resend.
            var delay = error.RetryAfter is { } seconds
                ? TimeSpan.FromSeconds(seconds)
                : TimeSpan.FromSeconds(Math.Min(BackoffCap, BackoffBase * Math.Pow(2, attempt)));
            return delay <= MaxRetryWait ? delay : null;
        }

        if (!RetryAfterFailure(method))
        {
            return null;
        }

        if (error.Code == ErrorCode.IdempotencyRequestInProgress)
        {
            return Backoff(attempt);
        }

        return error.Status >= 500 ? Backoff(attempt) : null;
    }

    private static JsonNode? ParseSuccess(int status, string text, HttpMethod method, string path)
    {
        if (status == 204 || string.IsNullOrEmpty(text))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            throw new InvalidResponseException(
                $"The API answered {status} with a body that is not JSON.", ErrorCode.InvalidResponse, status, method: method.Method, path: path);
        }
    }

    private static ManagementApiException Error(HttpResponseMessage response, string text, HttpMethod method, string path)
    {
        var status = (int)response.StatusCode;
        var retryAfter = response.Headers.TryGetValues("Retry-After", out var values) ? RetryAfterSeconds(values.FirstOrDefault()) : null;
        var location = response.Headers.Location?.OriginalString;
        string? code = null;
        string? message = null;
        JsonNode? details = null;
        try
        {
            if (JsonNode.Parse(text) is JsonObject payload && payload["error"] is JsonObject error
                && error["code"] is JsonValue c && c.TryGetValue<string>(out var codeText))
            {
                code = codeText;
                message = error["message"] is JsonValue m && m.TryGetValue<string>(out var messageText) ? messageText : null;
                details = error["details"]?.DeepClone();
            }
        }
        catch (JsonException)
        {
            // Not the API's error shape; described below.
        }

        if (code is null)
        {
            var contentType = response.Content.Headers.ContentType?.ToString() ?? "unknown content type";
            code = $"http_{status}";
            message = $"The API answered {status} without an error body ({contentType}).";
        }

        message ??= $"The API answered {status} {code}.";
        if (code == ErrorCode.IdempotencyReplayUnavailable)
        {
            message += ReplayUnavailableHint;
        }

        return ManagementApiException.Create(message, code, status, details, retryAfter, method.Method, path, location);
    }

    internal static double? RetryAfterSeconds(string? value)
    {
        if (value is null)
        {
            return null;
        }

        value = value.Trim();
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            return Math.Max(0, seconds);
        }

        if (DateTimeOffset.TryParseExact(value, "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            || DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out at))
        {
            return Math.Max(0, (at - DateTimeOffset.UtcNow).TotalSeconds);
        }

        return null;
    }

    private static string QueryString(IEnumerable<KeyValuePair<string, string?>>? query)
    {
        if (query is null)
        {
            return string.Empty;
        }

        var parts = query.Where(q => q.Value is not null)
            .Select(q => Uri.EscapeDataString(q.Key) + "=" + Uri.EscapeDataString(q.Value!))
            .ToList();
        return parts.Count == 0 ? string.Empty : "?" + string.Join("&", parts);
    }
}
