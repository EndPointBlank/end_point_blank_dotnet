using System.Text.RegularExpressions;
using EndPointBlank.Masking;

namespace EndPointBlank;

/// <summary>
/// Settings for the runtime SDK.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ClientId"/>, <see cref="ClientSecret"/>, <see cref="BaseUrl"/>, <see cref="LogBaseUrl"/>,
/// <see cref="AppName"/> and <see cref="Environment"/> fall back to <c>ENDPOINTBLANK_*</c> environment
/// variables. Precedence is resolved when the setting is read, not when the options are built:
/// an explicit value, then the environment variable, then the built-in default.
/// </para>
/// <para>
/// Setters validate on assignment, so a bad value fails at startup rather than on the first request.
/// </para>
/// </remarks>
public sealed class EndPointBlankOptions
{
    /// <summary>The default control-plane (intake) origin.</summary>
    public const string DefaultBaseUrl = "https://in.endpointblank.com";

    /// <summary>The default log-plane origin.</summary>
    public const string DefaultLogBaseUrl = "https://log.endpointblank.com";

    /// <summary>The default <see cref="CacheTtl"/>, in seconds.</summary>
    public const int DefaultCacheTtl = 300;

    /// <summary>The default <see cref="WorkerCount"/>.</summary>
    public const int DefaultWorkerCount = 4;

    /// <summary>The default <see cref="ShutdownTimeout"/>.</summary>
    public static readonly TimeSpan DefaultShutdownTimeout = TimeSpan.FromSeconds(5);

    private const string ApiSuffix = "/api";
    private const string DerivedBaseUrlSuffix = ".in.endpointblank.com";

    // app_portal's Organizations.Slug.valid?/1: a domain label of up to 20 [a-z0-9-] characters
    // that starts and ends alphanumeric, then "-" and 6 random characters. Copied, not loosened.
    private static readonly Regex Slug = new(
        @"\A[a-z0-9](?:[a-z0-9-]{0,18}[a-z0-9])?-[a-z0-9]{6}\z",
        RegexOptions.CultureInvariant);

    private string? _clientId;
    private string? _clientSecret;
    private string? _baseUrl;
    private string? _logBaseUrl;
    private string? _appName;
    private string? _environment;
    private int _cacheTtl = DefaultCacheTtl;
    private int _workerCount = DefaultWorkerCount;
    private TimeSpan _shutdownTimeout = DefaultShutdownTimeout;
    private int? _tokenTtl;
    private IReadOnlyList<MaskingRule> _maskingRules = Array.Empty<MaskingRule>();

    /// <summary>Reads an environment variable. Replaced in tests; defaults to the process environment.</summary>
    internal Func<string, string?> EnvironmentReader { get; set; } = System.Environment.GetEnvironmentVariable;

    /// <summary>Your EndPointBlank client ID; falls back to <c>ENDPOINTBLANK_CLIENT_ID</c>.</summary>
    public string? ClientId
    {
        get => NonEmpty(_clientId) ?? NonEmpty(EnvironmentReader("ENDPOINTBLANK_CLIENT_ID"));
        set => _clientId = value;
    }

    /// <summary>Your EndPointBlank client secret; falls back to <c>ENDPOINTBLANK_CLIENT_SECRET</c>.</summary>
    public string? ClientSecret
    {
        get => NonEmpty(_clientSecret) ?? NonEmpty(EnvironmentReader("ENDPOINTBLANK_CLIENT_SECRET"));
        set => _clientSecret = value;
    }

    /// <summary>
    /// The control-plane origin (authorize, access tokens, endpoint updates): the value set here, else
    /// <c>ENDPOINTBLANK_BASE_URL</c>, else — with <see cref="DeriveBaseUrlFromClientId"/> on and a
    /// slug-prefixed <see cref="ClientId"/> — <c>https://&lt;slug&gt;.in.endpointblank.com</c>, else
    /// <see cref="DefaultBaseUrl"/>. A trailing slash is dropped.
    /// </summary>
    /// <exception cref="ConfigurationException">On read, when the resolved value ends in <c>/api</c>.</exception>
    /// <exception cref="ArgumentException">On assignment, when the value ends in <c>/api</c>.</exception>
    public string BaseUrl
    {
        get => NormalizeBaseUrl(
            NonEmpty(_baseUrl)
            ?? NonEmpty(EnvironmentReader("ENDPOINTBLANK_BASE_URL"))
            ?? DerivedBaseUrl()
            ?? DefaultBaseUrl,
            nameof(BaseUrl));
        set => _baseUrl = CheckAssignedBaseUrl(value, nameof(BaseUrl));
    }

    /// <summary>
    /// The log-plane origin (requests, responses, logs, application errors): the value set here, else
    /// <c>ENDPOINTBLANK_LOG_BASE_URL</c>, else <see cref="DefaultLogBaseUrl"/>. Never derived from the client ID.
    /// </summary>
    /// <exception cref="ConfigurationException">On read, when the resolved value ends in <c>/api</c>.</exception>
    /// <exception cref="ArgumentException">On assignment, when the value ends in <c>/api</c>.</exception>
    public string LogBaseUrl
    {
        get => NormalizeBaseUrl(
            NonEmpty(_logBaseUrl) ?? NonEmpty(EnvironmentReader("ENDPOINTBLANK_LOG_BASE_URL")) ?? DefaultLogBaseUrl,
            nameof(LogBaseUrl));
        set => _logBaseUrl = CheckAssignedBaseUrl(value, nameof(LogBaseUrl));
    }

    /// <summary>Application name reported to the API; falls back to <c>ENDPOINTBLANK_APP_NAME</c>.</summary>
    public string? AppName
    {
        get => NonEmpty(_appName) ?? NonEmpty(EnvironmentReader("ENDPOINTBLANK_APP_NAME"));
        set => _appName = value;
    }

    /// <summary>Runtime environment name (e.g. <c>"production"</c>); falls back to <c>ENDPOINTBLANK_ENV</c>.</summary>
    public string? Environment
    {
        get => NonEmpty(_environment) ?? NonEmpty(EnvironmentReader("ENDPOINTBLANK_ENV"));
        set => _environment = value;
    }

    /// <summary>Number of background workers used when <see cref="LogMode"/> is <see cref="EndPointBlank.LogMode.Delayed"/> (default 4).</summary>
    /// <exception cref="ArgumentOutOfRangeException">When assigned less than 1.</exception>
    public int WorkerCount
    {
        get => _workerCount;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _workerCount = value;
        }
    }

    /// <summary>
    /// How long disposing the runtime waits for queued reports (<see cref="EndPointBlank.LogMode.Delayed"/>) to be
    /// sent before it cancels the sends in flight and drops the rest (default 5 seconds).
    /// <see cref="Timeout.InfiniteTimeSpan"/>, or any value longer than a timer can measure (such as
    /// <see cref="TimeSpan.MaxValue"/>), waits until everything queued is sent and reads back as
    /// <see cref="Timeout.InfiniteTimeSpan"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">When assigned any other negative value.</exception>
    public TimeSpan ShutdownTimeout
    {
        get => _shutdownTimeout;
        set
        {
            if (value == Timeout.InfiniteTimeSpan || value > MaxFiniteShutdownTimeout)
            {
                _shutdownTimeout = Timeout.InfiniteTimeSpan;
                return;
            }

            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            _shutdownTimeout = value;
        }
    }

    /// <summary>The longest finite <see cref="ShutdownTimeout"/>: what timers and <c>Task.WaitAsync</c> accept.</summary>
    internal static readonly TimeSpan MaxFiniteShutdownTimeout = TimeSpan.FromMilliseconds(int.MaxValue);

    /// <summary><see cref="EndPointBlank.LogMode.Direct"/> (default) sends each report as written; <see cref="EndPointBlank.LogMode.Delayed"/> queues them.</summary>
    public LogMode LogMode { get; set; } = LogMode.Direct;

    /// <summary>
    /// Optional custom API-version detection, overriding the built-in header/query/path lookup.
    /// Answers the version (e.g. <c>"1"</c>) or <c>null</c>.
    /// </summary>
    public Func<InboundRequest, string?>? VersionFinder { get; set; }

    /// <summary>Overrides the app version sent with endpoint registration (<c>app_version</c>).</summary>
    public string? ApplicationVersion { get; set; }

    /// <summary>Optional access-token TTL in seconds, sent to the token endpoint as <c>token_ttl</c>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">When assigned a value less than 1.</exception>
    public int? TokenTtl
    {
        get => _tokenTtl;
        set
        {
            if (value is { } ttl)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(ttl, 1, nameof(TokenTtl));
            }

            _tokenTtl = value;
        }
    }

    /// <summary>
    /// Seconds a successful authorization is cached (keyed on the caller's credential, route pattern,
    /// method, application and version). <c>0</c> disables the cache. Default 300.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// When assigned a negative number: use <c>0</c> to disable the cache.
    /// </exception>
    public int CacheTtl
    {
        get => _cacheTtl;
        set
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(CacheTtl),
                    value,
                    $"CacheTtl must be 0 or more seconds, got {value}. Set it to 0 to disable the authorization " +
                    "cache; a negative value is not accepted as another way of saying that.");
            }

            _cacheTtl = value;
        }
    }

    /// <summary>
    /// Whether the per-request <c>scheme</c>/<c>host</c>/<c>port</c> report honors
    /// <c>X-Forwarded-Proto</c>/<c>-Host</c>/<c>-Port</c> (last hop). Default <c>true</c>; turn it off
    /// for a deployment reachable directly with no proxy in front.
    /// </summary>
    public bool TrustProxyHeaders { get; set; } = true;

    /// <summary>
    /// When neither <see cref="BaseUrl"/> nor <c>ENDPOINTBLANK_BASE_URL</c> is set, call
    /// <c>https://&lt;slug&gt;.in.endpointblank.com</c> for a slug-prefixed <see cref="ClientId"/>.
    /// Default <c>false</c>, until DNS and TLS for <c>*.in.endpointblank.com</c> are live.
    /// </summary>
    public bool DeriveBaseUrlFromClientId { get; set; }

    /// <summary>Ordered client-side masking rules applied to every record before it is sent.</summary>
    public IReadOnlyList<MaskingRule> MaskingRules
    {
        get => _maskingRules;
        set => _maskingRules = value ?? Array.Empty<MaskingRule>();
    }

    /// <summary>
    /// Optional hook run after rule-based masking: receives the wire payload and its record type
    /// (<c>"request"</c>, <c>"response"</c>, <c>"error"</c>) and answers the payload to send.
    /// </summary>
    public Func<System.Text.Json.Nodes.JsonObject, string, System.Text.Json.Nodes.JsonObject>? MaskHook { get; set; }

    /// <summary><c>{BaseUrl}/api/authorize</c>.</summary>
    public string AuthorizeUrl => BaseUrl + "/api/authorize";

    /// <summary><c>{BaseUrl}/api/access_token</c>.</summary>
    public string AccessTokenUrl => BaseUrl + "/api/access_token";

    /// <summary><c>{BaseUrl}/api/application_updates</c>.</summary>
    public string EndpointUpdateUrl => BaseUrl + "/api/application_updates";

    /// <summary><c>{LogBaseUrl}/api/application_logs</c>.</summary>
    public string LogUrl => LogBaseUrl + "/api/application_logs";

    /// <summary><c>{LogBaseUrl}/api/application_errors</c>.</summary>
    public string ApplicationErrorsUrl => LogBaseUrl + "/api/application_errors";

    /// <summary><c>{LogBaseUrl}/api/application_requests</c>.</summary>
    public string RequestsUrl => LogBaseUrl + "/api/application_requests";

    /// <summary><c>{LogBaseUrl}/api/application_responses</c>.</summary>
    public string ResponsesUrl => LogBaseUrl + "/api/application_responses";

    /// <summary>
    /// The organization slug a <paramref name="clientId"/> names, or <c>null</c> for one without it.
    /// The part before the first <c>.</c> must have the exact shape of an organization slug, and
    /// something must follow the dot; "contains a dot" is not enough (a legacy <c>my.client</c>
    /// keeps calling the default intake).
    /// </summary>
    /// <param name="clientId">A client ID.</param>
    /// <returns>The slug, or <c>null</c>.</returns>
    public static string? ClientIdSlug(string? clientId)
    {
        if (string.IsNullOrEmpty(clientId))
        {
            return null;
        }

        var dot = clientId.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0 || dot == clientId.Length - 1)
        {
            return null;
        }

        var slug = clientId[..dot];
        return Slug.IsMatch(slug) ? slug : null;
    }

    /// <summary>A copy of these options, so a configuration change can be validated before it is applied.</summary>
    /// <returns>The copy.</returns>
    public EndPointBlankOptions Clone()
    {
        var copy = (EndPointBlankOptions)MemberwiseClone();
        copy._maskingRules = _maskingRules.ToArray();
        return copy;
    }

    private string? DerivedBaseUrl()
    {
        if (!DeriveBaseUrlFromClientId)
        {
            return null;
        }

        var slug = ClientIdSlug(ClientId);
        return slug is null ? null : "https://" + slug + DerivedBaseUrlSuffix;
    }

    private static string? NonEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static string? CheckAssignedBaseUrl(string? value, string name)
    {
        if (!string.IsNullOrEmpty(value) && EndsInApi(value))
        {
            throw new ArgumentException(ApiSuffixMessage(value, name), name);
        }

        return value;
    }

    private static string NormalizeBaseUrl(string value, string name)
    {
        // A trailing slash is unambiguous to fix; a base URL that already ends in /api is not, since
        // every URL builder here appends /api/... again on top of it.
        if (EndsInApi(value))
        {
            throw new ConfigurationException(ApiSuffixMessage(value, name));
        }

        return value.TrimEnd('/');
    }

    private static bool EndsInApi(string value) => value.TrimEnd('/').EndsWith(ApiSuffix, StringComparison.Ordinal);

    private static string ApiSuffixMessage(string value, string name)
    {
        var stripped = value.TrimEnd('/');
        return $"{name} is set to '{value}', which already ends in '{ApiSuffix}'. {name} must be the bare origin " +
               "the API is served from (e.g. 'https://in.endpointblank.com'), not the API path itself -- this SDK " +
               $"builds request URLs by appending '{ApiSuffix}/...' to {name}, so leaving the suffix in would send " +
               $"requests to '{stripped}{ApiSuffix}/...'. Remove the trailing '{ApiSuffix}' from {name}.";
    }
}
