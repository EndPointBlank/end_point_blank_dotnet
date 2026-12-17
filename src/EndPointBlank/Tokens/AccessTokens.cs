using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using EndPointBlank.Internal;
using Microsoft.Extensions.Logging;

namespace EndPointBlank.Tokens;

/// <summary>
/// This process's access tokens for calling providers, one per application environment.
/// </summary>
/// <remarks>
/// <para>
/// A token is cached under the canonical base URL intake resolved the request to, not under the URL the
/// caller supplied, so later calls anywhere under that base URL reuse it. Lookup is exact-or-path-prefix,
/// longest match winning, with no normalization: a miss costs one extra request, never a wrong answer.
/// </para>
/// <para>
/// Tokens are refreshed when they are within 2 minutes of expiry. Why a mint failed is kept per target
/// (at most 64 targets) and read back with <see cref="LastFailure"/>.
/// </para>
/// <para>
/// Thread-safe: reads take a snapshot that writes replace rather than mutate. Mints are serialized by one
/// asynchronous lock (as in the Python SDK); <see cref="Invalidate"/> and <see cref="Clear"/> never wait for it.
/// </para>
/// </remarks>
public sealed class AccessTokens
{
    internal const int FailureCap = 64;
    private static readonly TimeSpan RefreshBuffer = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan MinTtl = TimeSpan.FromSeconds(30);

    private readonly Func<EndPointBlankOptions> _options;
    private readonly IntakeHttp _http;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    // Held across the network call of a mint, so that concurrent callers for a token wait for one mint.
    private readonly SemaphoreSlim _lock = new(1, 1);

    // Held only to swap the snapshots below; never across I/O, so a synchronous wait on it is brief.
    private readonly object _writeLock = new();
    private Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private Dictionary<string, TokenResult> _failures = new(StringComparer.Ordinal);
    private List<string> _failureOrder = new();

    internal AccessTokens(Func<EndPointBlankOptions> options, IntakeHttp http, ILogger logger, TimeProvider time)
    {
        _options = options;
        _http = http;
        _logger = logger;
        _time = time;
    }

    /// <summary>
    /// A valid access token for <paramref name="baseUrl"/>, minting one when no usable entry covers it,
    /// or <c>null</c> when none could be minted (call <see cref="TokenResultAsync"/> for the reason).
    /// </summary>
    /// <param name="baseUrl">The URL you are about to call.</param>
    /// <param name="cancellationToken">Cancels the mint.</param>
    /// <returns>The token, or <c>null</c>.</returns>
    /// <exception cref="ConfigurationException">When the client ID or secret is missing.</exception>
    public async Task<string?> TokenAsync(string baseUrl, CancellationToken cancellationToken = default)
    {
        if (TargetUrl.Strip(baseUrl) is null)
        {
            return null;
        }

        var result = await TokenResultAsync(baseUrl, cancellationToken).ConfigureAwait(false);
        return result.Token;
    }

    /// <summary>
    /// Like <see cref="TokenAsync"/>, but answers the whole result for this call. Use this, not
    /// <see cref="TokenAsync"/> then <see cref="LastFailure"/>, when the reason matters: the failure record is
    /// shared per target and another call can change it in between.
    /// </summary>
    /// <param name="baseUrl">The URL you are about to call. Userinfo, query and fragment are removed.</param>
    /// <param name="cancellationToken">Cancels the mint.</param>
    /// <returns>A <see cref="TokenOutcome.Success"/> result (status <c>null</c> when served from the cache) or the failed mint's result.</returns>
    /// <exception cref="ArgumentException">When the URL is not an absolute http or https URL with a host.</exception>
    /// <exception cref="ConfigurationException">When the client ID or secret is missing.</exception>
    public async Task<TokenResult> TokenResultAsync(string baseUrl, CancellationToken cancellationToken = default)
    {
        var url = TargetUrl.Strip(baseUrl)
            ?? throw new ArgumentException("an access token needs an absolute http or https URL with a host", nameof(baseUrl));

        if (CachedResult(url) is { } cached)
        {
            return cached;
        }

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (CachedResult(url) is { } filled)
            {
                return filled;
            }

            var matchedKey = MatchKey(url, _entries);
            var result = await MintAsync(url, cancellationToken).ConfigureAwait(false);

            if (result.Outcome == TokenOutcome.Success)
            {
                var payload = result.Payload!;
                var key = payload["base_url"]!.GetValue<string>();
                var entry = new Entry(payload["token"]!.GetValue<string>(), ParseExpiry(payload["expired_at"]));
                lock (_writeLock)
                {
                    var entries = new Dictionary<string, Entry>(_entries, StringComparer.Ordinal);
                    if (matchedKey is not null && matchedKey != key)
                    {
                        entries.Remove(matchedKey);
                    }

                    entries[key] = entry;
                    Volatile.Write(ref _entries, entries);
                    ForgetFailures(url, key);
                }

                return result;
            }

            lock (_writeLock)
            {
                if (matchedKey is not null)
                {
                    var entries = new Dictionary<string, Entry>(_entries, StringComparer.Ordinal);
                    entries.Remove(matchedKey);
                    Volatile.Write(ref _entries, entries);
                }

                RecordFailure(url, result);
            }

            if (result.Outcome == TokenOutcome.CredentialRejected)
            {
                _logger.LogError(
                    "EndPointBlank rejected the credential while generating an access token for {Url} (HTTP 401). Retrying will " +
                    "not help: the client_id/client_secret is invalid or revoked and must be re-issued.",
                    url);
            }
            else
            {
                _logger.LogError("Failed to generate access token for {Url}: {Reason}", url, FailureReason(result));
            }

            return result;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Whether a token covering <paramref name="baseUrl"/> has 30 or more seconds left.</summary>
    /// <param name="baseUrl">The URL.</param>
    /// <returns><c>true</c> when one does.</returns>
    public bool Exists(string baseUrl)
    {
        var url = TargetUrl.Strip(baseUrl);
        var entries = Volatile.Read(ref _entries);
        var key = MatchKey(url, entries);
        return key is not null && entries[key].ExpiredAt > _time.GetUtcNow() + MinTtl;
    }

    /// <summary>
    /// The most recent mint failure covering <paramref name="baseUrl"/>, or <c>null</c>. Dropped as soon as a
    /// mint covering the same URL works.
    /// </summary>
    /// <param name="baseUrl">The URL you asked for a token for.</param>
    /// <returns>The recorded failure, or <c>null</c>.</returns>
    public TokenResult? LastFailure(string baseUrl)
    {
        var failures = Volatile.Read(ref _failures);
        var key = MatchKey(TargetUrl.Strip(baseUrl), failures);
        return key is null ? null : failures[key];
    }

    /// <summary>
    /// Discards a held token, but only if it is still the one the caller had: of the requests rejected for
    /// one stale token, only the first causes a new mint. Never waits for a mint in progress.
    /// </summary>
    /// <param name="staleToken">The token the caller was rejected for.</param>
    public void Invalidate(string? staleToken)
    {
        if (staleToken is null)
        {
            return;
        }

        lock (_writeLock)
        {
            if (!_entries.Values.Any(e => e.Token == staleToken))
            {
                return;
            }

            var entries = _entries.Where(e => e.Value.Token != staleToken).ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
            Volatile.Write(ref _entries, entries);
        }
    }

    /// <summary>
    /// Discards every held token and every recorded failure. Never waits for a mint in progress; a mint that
    /// completes afterwards stores its fresh token.
    /// </summary>
    public void Clear()
    {
        lock (_writeLock)
        {
            Volatile.Write(ref _entries, new Dictionary<string, Entry>(StringComparer.Ordinal));
            Volatile.Write(ref _failures, new Dictionary<string, TokenResult>(StringComparer.Ordinal));
            _failureOrder = new List<string>();
        }
    }

    /// <summary>
    /// Requests a new token from intake and classifies the answer: by status first, then — on a 2xx only —
    /// by whether the body carries a usable token and base URL.
    /// </summary>
    internal async Task<TokenResult> MintAsync(string url, CancellationToken cancellationToken)
    {
        var options = _options();
        var body = new JsonObject { ["base_url"] = url };
        if (options.TokenTtl is { } ttl)
        {
            body["token_ttl"] = ttl;
        }

        var response = await _http.PostAsync(options.AccessTokenUrl, IntakeHttp.IntakeHeader(options), body, cancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            _logger.LogError("Access token request to {Url} did not complete", url);
            return new TokenResult(TokenOutcome.TransportError);
        }

        var status = response.StatusCode;
        _logger.LogInformation("Access token response: {Status}", status);
        var outcome = status switch
        {
            >= 200 and < 300 => TokenOutcome.Success,
            401 => TokenOutcome.CredentialRejected,
            >= 400 and < 500 => TokenOutcome.RequestRejected,
            _ => TokenOutcome.ServerError,
        };

        JsonObject? payload = null;
        try
        {
            payload = JsonNode.Parse(response.Body ?? string.Empty) as JsonObject;
        }
        catch (JsonException)
        {
            _logger.LogError("Failed to parse access token response");
        }

        if (outcome == TokenOutcome.Success && !(IsPresent(payload, "token") && IsPresent(payload, "base_url")))
        {
            outcome = TokenOutcome.ServerError;
        }

        return new TokenResult(outcome, status, payload);
    }

    private static bool IsPresent(JsonObject? payload, string name) =>
        payload is not null
        && payload.TryGetPropertyValue(name, out var node)
        && node is JsonValue value
        && value.TryGetValue<string>(out var text)
        && text.Length > 0;

    private TokenResult? CachedResult(string url)
    {
        var entries = Volatile.Read(ref _entries);
        var key = MatchKey(url, entries);
        if (key is null)
        {
            return null;
        }

        var entry = entries[key];
        if (entry.ExpiredAt <= _time.GetUtcNow() + RefreshBuffer)
        {
            return null;
        }

        return new TokenResult(TokenOutcome.Success, null, new JsonObject
        {
            ["token"] = entry.Token,
            ["base_url"] = key,
            ["expired_at"] = entry.ExpiredAt.ToString("o", CultureInfo.InvariantCulture),
        });
    }

    private static string? MatchKey<T>(string? url, Dictionary<string, T> entries)
    {
        if (string.IsNullOrEmpty(url))
        {
            return null;
        }

        string? best = null;
        foreach (var key in entries.Keys)
        {
            if ((url == key || url.StartsWith(key + "/", StringComparison.Ordinal)) && (best is null || key.Length > best.Length))
            {
                best = key;
            }
        }

        return best;
    }

    /// <summary>Called with <see cref="_writeLock"/> held.</summary>
    private void RecordFailure(string url, TokenResult result)
    {
        // Failures are keyed on URLs a caller can invent without limit, so the map is bounded on insert.
        var failures = new Dictionary<string, TokenResult>(_failures, StringComparer.Ordinal);
        var order = new List<string>(_failureOrder);
        if (!failures.ContainsKey(url))
        {
            order.Add(url);
        }

        failures[url] = result;
        while (order.Count > FailureCap)
        {
            failures.Remove(order[0]);
            order.RemoveAt(0);
        }

        _failureOrder = order;
        Volatile.Write(ref _failures, failures);
    }

    /// <summary>Called with <see cref="_writeLock"/> held.</summary>
    private void ForgetFailures(string url, string key)
    {
        if (_failures.Count == 0)
        {
            return;
        }

        bool Answered(string failed) => failed == url || failed == key || failed.StartsWith(key + "/", StringComparison.Ordinal);
        var failures = _failures.Where(f => !Answered(f.Key)).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        _failureOrder = _failureOrder.Where(f => !Answered(f)).ToList();
        Volatile.Write(ref _failures, failures);
    }

    private static string FailureReason(TokenResult result)
    {
        if (result.Outcome == TokenOutcome.TransportError)
        {
            return "no response";
        }

        var payload = result.Payload;
        string? detail = null;
        if (payload is not null && payload.TryGetPropertyValue("error", out var error) && error is not null)
        {
            detail = error is JsonValue v && v.TryGetValue<string>(out var s) ? s : error.ToJsonString();
        }

        if (result.Status is >= 200 and < 300)
        {
            if (payload is null)
            {
                return $"HTTP {result.Status} with no usable body";
            }

            if (!string.IsNullOrEmpty(detail))
            {
                return detail;
            }

            return IsPresent(payload, "token") ? "response carried a token but no base_url" : "no token in response";
        }

        return string.IsNullOrEmpty(detail) ? $"HTTP {result.Status}" : $"HTTP {result.Status}: {detail}";
    }

    private DateTimeOffset ParseExpiry(JsonNode? value)
    {
        if (value is JsonValue v && v.TryGetValue<string>(out var text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            return parsed;
        }

        return _time.GetUtcNow().AddHours(1);
    }

    private sealed record Entry(string Token, DateTimeOffset ExpiredAt);
}
