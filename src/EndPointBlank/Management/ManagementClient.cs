using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EndPointBlank.Management;

/// <summary>Settings for a <see cref="ManagementClient"/>.</summary>
public sealed class ManagementClientOptions
{
    /// <summary>
    /// A management API key (<c>epb_mk_...</c>, created in the portal). Sent only as
    /// <c>Authorization: Bearer &lt;key&gt;</c> to <see cref="BaseUrl"/>; never shown in an error, a log line or <c>ToString</c>.
    /// </summary>
    public string? Key { get; set; }

    /// <summary>The portal's URL; requests go to <c>&lt;BaseUrl&gt;/api/v1/...</c>. Default <c>https://app.endpointblank.com</c>.</summary>
    public string BaseUrl { get; set; } = ManagementClient.DefaultBaseUrl;

    /// <summary>How many times one call is retried (default 2; 0 turns retries off).</summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>The longest <c>Retry-After</c> waited out before retrying (default 60 seconds); a longer one raises <see cref="RateLimitedException"/> at once.</summary>
    public TimeSpan MaxRetryWait { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The time one attempt may take (default 30 seconds).</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The handler requests are sent through (a proxy or a test stub); a pooled <see cref="SocketsHttpHandler"/> by default.</summary>
    public HttpMessageHandler? HttpMessageHandler { get; set; }

    /// <summary>Where retries are logged; nothing by default. Neither the key nor a secret is ever logged.</summary>
    public ILoggerFactory? LoggerFactory { get; set; }

    /// <summary>Replaces the wait between retries. For tests.</summary>
    internal Func<TimeSpan, CancellationToken, Task>? Delay { get; set; }
}

/// <summary>
/// A client for the EndPointBlank organization management API (<c>/api/v1</c> on the portal): API packages,
/// clients, package assignments and direct grants, applications, environments and runtime credentials, and
/// the managed clients you run for your customers.
/// </summary>
/// <remarks>
/// <para>
/// Separate from the runtime SDK: configured only by its constructor, never by <see cref="EndPointBlankOptions"/>
/// or an <c>ENDPOINTBLANK_*</c> variable. The only credential it sends is the management key; the runtime
/// client ID and secret are never sent to <c>/api/v1</c>, and the management key is never sent to intake.
/// </para>
/// <para>
/// Every POST carries an <c>Idempotency-Key</c> (generated, or the one you pass), the same on each retry. A
/// call is retried up to <see cref="ManagementClientOptions.MaxRetries"/> times: a 429 after its
/// <c>Retry-After</c>; a 5xx or no answer, with backoff, for GET, DELETE and POST — never PATCH; a POST
/// answered <c>idempotency_request_in_progress</c>, with the same key.
/// </para>
/// <para>Thread-safe; build one and share it.</para>
/// </remarks>
public sealed class ManagementClient : IDisposable
{
    /// <summary>The default portal URL.</summary>
    public const string DefaultBaseUrl = "https://app.endpointblank.com";

    /// <summary>The most items one page can hold.</summary>
    public const int MaxPageSize = 100;

    private static readonly Regex KeyFormat = new(@"\Aepb_mk_[A-Za-z0-9_-]+\z", RegexOptions.CultureInvariant);

    private readonly ManagementTransport _transport;

    /// <summary>Creates a client with the default settings.</summary>
    /// <param name="key">A management API key (<c>epb_mk_...</c>).</param>
    /// <exception cref="ConfigurationException">When <paramref name="key"/> is not a management key.</exception>
    public ManagementClient(string key) : this(new ManagementClientOptions { Key = key })
    {
    }

    /// <summary>Creates a client.</summary>
    /// <param name="options">The settings.</param>
    /// <exception cref="ConfigurationException">When the key is not a management key. The value is not repeated.</exception>
    /// <exception cref="ArgumentException">When the base URL is not an http or https URL, or carries userinfo, a query or a fragment.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// When <see cref="ManagementClientOptions.MaxRetries"/> or <see cref="ManagementClientOptions.MaxRetryWait"/> is
    /// negative, or <see cref="ManagementClientOptions.Timeout"/> is not positive (nor infinite).
    /// </exception>
    public ManagementClient(ManagementClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var key = options.Key?.Trim();
        if (key is null || !KeyFormat.IsMatch(key))
        {
            throw new ConfigurationException(
                "ManagementClient needs a management API key: 'epb_mk_' followed by letters, digits, '-' and '_' only " +
                "(create one in the EndPointBlank portal; check for a line break or space pasted into it). Runtime " +
                "client_id/client_secret credentials can't be used for the management API.");
        }

        if (options.MaxRetries < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.MaxRetries, "MaxRetries must be 0 or more.");
        }

        if (options.Timeout <= TimeSpan.Zero && options.Timeout != System.Threading.Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Timeout, "Timeout must be positive or Timeout.InfiniteTimeSpan.");
        }

        if (options.MaxRetryWait < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.MaxRetryWait, "MaxRetryWait must be zero or more.");
        }

        BaseUrl = CheckBaseUrl(options.BaseUrl);
        var logger = (options.LoggerFactory ?? NullLoggerFactory.Instance).CreateLogger("EndPointBlank.Management");
        _transport = new ManagementTransport(key, BaseUrl, options.MaxRetries, options.MaxRetryWait, options.Timeout, options.HttpMessageHandler, logger);
        if (options.Delay is { } delay)
        {
            _transport.Delay = delay;
        }

        ApiPackages = new ApiPackagesResource(_transport);
        Endpoints = new EndpointsResource(_transport);
        Clients = new ClientsResource(_transport);
        Applications = new ApplicationsResource(_transport, string.Empty);
        Environments = new EnvironmentsResource(_transport, string.Empty);
        Credentials = new CredentialsResource(_transport, string.Empty);
    }

    /// <summary>The portal URL requests go to (without <c>/api/v1</c>).</summary>
    public string BaseUrl { get; }

    /// <summary>How many times one call is retried.</summary>
    public int MaxRetries => _transport.MaxRetries;

    /// <summary>The <c>User-Agent</c> every request carries.</summary>
    public static string UserAgent => ManagementTransport.UserAgent;

    /// <summary><c>/api_packages</c> and the endpoints each publishes.</summary>
    public ApiPackagesResource ApiPackages { get; }

    /// <summary><c>GET /endpoints</c>.</summary>
    public EndpointsResource Endpoints { get; }

    /// <summary><c>/clients</c>, their package assignments, direct grants, claim invites and portal sessions.</summary>
    public ClientsResource Clients { get; }

    /// <summary><c>/applications</c> and their environments.</summary>
    public ApplicationsResource Applications { get; }

    /// <summary><c>/environments</c>.</summary>
    public EnvironmentsResource Environments { get; }

    /// <summary><c>/credentials</c>.</summary>
    public CredentialsResource Credentials { get; }

    internal ManagementTransport Transport => _transport;

    /// <summary><c>GET /organization</c>: the organization the key belongs to, and the key's name and scope.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The organization.</returns>
    public async Task<Organization> GetOrganizationAsync(CancellationToken cancellationToken = default) =>
        new(await ManagementResource.OneAsync(_transport, HttpMethod.Get, "/organization", null, null, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// The applications, environments and credentials of one of your managed clients, sent under
    /// <c>/clients/&lt;clientId&gt;/...</c>. Every call answers <c>not_found</c> once the customer has claimed it.
    /// </summary>
    /// <param name="clientId">The managed client's id.</param>
    /// <returns>The managed client's resources.</returns>
    public ManagedClient ForManagedClient(string clientId) => new(_transport, clientId);

    /// <inheritdoc />
    public override string ToString() => $"ManagementClient {{ BaseUrl = {BaseUrl}, Key = epb_mk_[REDACTED], MaxRetries = {MaxRetries} }}";

    /// <summary>Releases the connection pool.</summary>
    public void Dispose() => _transport.Dispose();

    private static string CheckBaseUrl(string? baseUrl)
    {
        var text = baseUrl?.Trim();
        if (string.IsNullOrEmpty(text) || !Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || string.IsNullOrEmpty(uri.Host)
            || !text.Contains("://", StringComparison.Ordinal))
        {
            throw new ArgumentException("BaseUrl must be an http or https URL", nameof(baseUrl));
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || text.Contains('?', StringComparison.Ordinal) || text.Contains('#', StringComparison.Ordinal))
        {
            throw new ArgumentException("BaseUrl must not carry userinfo, a query or a fragment", nameof(baseUrl));
        }

        return text.TrimEnd('/');
    }
}

/// <summary>A managed client's applications, environments and credentials (<c>/clients/&lt;id&gt;/...</c>).</summary>
public sealed class ManagedClient
{
    internal ManagedClient(ManagementTransport transport, string clientId)
    {
        var prefix = "/clients/" + ManagementResource.Seg(clientId, nameof(clientId));
        ClientId = clientId;
        Applications = new ApplicationsResource(transport, prefix);
        Environments = new EnvironmentsResource(transport, prefix);
        Credentials = new CredentialsResource(transport, prefix);
    }

    /// <summary>The managed client's id.</summary>
    public string ClientId { get; }

    /// <summary>Its applications.</summary>
    public ApplicationsResource Applications { get; }

    /// <summary>Its environments.</summary>
    public EnvironmentsResource Environments { get; }

    /// <summary>Its credentials.</summary>
    public CredentialsResource Credentials { get; }

    /// <inheritdoc />
    public override string ToString() => $"ManagedClient {{ ClientId = {ClientId} }}";
}

/// <summary>Request plumbing shared by the resources.</summary>
public abstract class ManagementResource
{
    private protected ManagementResource(ManagementTransport transport, string prefix)
    {
        Transport = transport;
        Prefix = prefix;
    }

    private protected ManagementTransport Transport { get; }

    private protected string Prefix { get; }

    /// <summary>
    /// An id as one escaped path segment. An id made only of dots is refused: it would be resolved as a
    /// dot-segment and change which resource the call acts on.
    /// </summary>
    internal static string Seg(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{name} must be a non-empty string id", name);
        }

        if (value.All(c => c == '.'))
        {
            throw new ArgumentException($"{name} must be an id, not a dot path segment", name);
        }

        return Uri.EscapeDataString(value);
    }

    internal static void CheckLimit(int? limit)
    {
        if (limit is { } l && (l < 1 || l > ManagementClient.MaxPageSize))
        {
            throw new ArgumentOutOfRangeException(nameof(limit), l, $"limit must be from 1 to {ManagementClient.MaxPageSize}");
        }
    }

    internal static async Task<JsonObject> OneAsync(ManagementTransport transport, HttpMethod method, string path, JsonObject? body, string? idempotencyKey, CancellationToken cancellationToken)
    {
        var payload = await transport.SendAsync(method, path, null, body, idempotencyKey, cancellationToken).ConfigureAwait(false);
        return Data(payload, method, path) as JsonObject ?? throw Invalid(method, path);
    }

    internal static JsonNode Data(JsonNode? payload, HttpMethod method, string path) =>
        payload is JsonObject o && o.TryGetPropertyValue("data", out var data) && data is not null ? data : throw Invalid(method, path);

    internal static InvalidResponseException Invalid(HttpMethod method, string path) =>
        new("The API answered without the expected data.", ErrorCode.InvalidResponse, method: method.Method, path: path);

    private protected Task<JsonObject> CallAsync(HttpMethod method, string path, JsonObject? body, string? idempotencyKey, CancellationToken cancellationToken) =>
        OneAsync(Transport, method, Prefix + path, body, idempotencyKey, cancellationToken);

    private protected async Task<Page<T>> PageAsync<T>(
        Func<JsonObject, T> map, string path, int? limit, string? after, CancellationToken cancellationToken, params KeyValuePair<string, string?>[] filters)
    {
        CheckLimit(limit);
        var query = new List<KeyValuePair<string, string?>>
        {
            new("limit", limit?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("after", after),
        };
        query.AddRange(filters);
        var full = Prefix + path;
        var payload = await Transport.SendAsync(HttpMethod.Get, full, query, null, null, cancellationToken).ConfigureAwait(false);
        if (Data(payload, HttpMethod.Get, full) is not JsonArray items)
        {
            throw Invalid(HttpMethod.Get, full);
        }

        var next = payload is JsonObject o && o["next_cursor"] is JsonValue v && v.TryGetValue<string>(out var cursor) && cursor.Length > 0 ? cursor : null;
        return new Page<T>(items.OfType<JsonObject>().Select(map).ToArray(), next);
    }

    private protected async Task<Deleted> DeletedAsync(string path, CancellationToken cancellationToken)
    {
        var full = Prefix + path;
        var payload = await Transport.SendAsync(HttpMethod.Delete, full, null, null, null, cancellationToken).ConfigureAwait(false);
        var data = Data(payload, HttpMethod.Delete, full) as JsonObject ?? throw Invalid(HttpMethod.Delete, full);
        return new Deleted(data, (payload as JsonObject)?["warnings"]);
    }

    /// <summary>Every item of every page; <paramref name="limit"/> is checked now, not on the first iteration.</summary>
    private protected static IAsyncEnumerable<T> All<T>(Func<int?, string?, CancellationToken, Task<Page<T>>> fetch, int? limit)
    {
        CheckLimit(limit);
        return Pages(fetch, limit);
    }

    private static async IAsyncEnumerable<T> Pages<T>(
        Func<int?, string?, CancellationToken, Task<Page<T>>> fetch, int? limit, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        string? after = null;
        while (true)
        {
            var page = await fetch(limit, after, cancellationToken).ConfigureAwait(false);
            foreach (var item in page.Items)
            {
                yield return item;
            }

            if (page.NextCursor is null)
            {
                yield break;
            }

            if (page.NextCursor == after)
            {
                // A server answering the same cursor again would otherwise loop forever.
                throw new InvalidResponseException("The API answered the same next_cursor twice, so paging stopped.", ErrorCode.InvalidResponse);
            }

            after = page.NextCursor;
        }
    }

    private protected static JsonObject Compact(params (string Key, JsonNode? Value)[] fields)
    {
        var o = new JsonObject();
        foreach (var (key, value) in fields)
        {
            if (value is not null)
            {
                o[key] = value;
            }
        }

        return o;
    }
}
