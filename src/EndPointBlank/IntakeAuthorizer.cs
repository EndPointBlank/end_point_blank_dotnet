using System.Text.Json;
using System.Text.Json.Nodes;
using EndPointBlank.Internal;
using Microsoft.Extensions.Logging;

namespace EndPointBlank;

/// <summary>
/// Asks EndPointBlank whether an incoming request may proceed: <see cref="AuthorizeAsync"/> (a grant must
/// cover this endpoint) and <see cref="AuthenticateAsync"/> (the caller's credential must be valid). Both
/// POST to <c>{BaseUrl}/api/authorize</c> with the same field names, authenticating as this service with Basic.
/// </summary>
public sealed class IntakeAuthorizer
{
    private readonly Func<EndPointBlankOptions> _options;
    private readonly IntakeHttp _http;
    private readonly AuthenticationCache _cache;
    private readonly ILogger _logger;

    internal IntakeAuthorizer(Func<EndPointBlankOptions> options, IntakeHttp http, AuthenticationCache cache, ILogger logger)
    {
        _options = options;
        _http = http;
        _cache = cache;
        _logger = logger;
    }

    /// <summary>
    /// Authorizes <paramref name="request"/> for the endpoint <paramref name="path"/>. A 201 records the
    /// grant on the current request (caller's source application environment, its organization, any
    /// deprecation) and is cached for <c>CacheTtl</c> seconds; a cache hit answers a 201 with no body.
    /// </summary>
    /// <param name="request">The incoming request.</param>
    /// <param name="path">The route pattern (<c>/students/{id}</c>), never the concrete URL.</param>
    /// <param name="version">The detected API version, or <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Intake's answer, or <c>null</c> when it never answered (or the call could not be made).</returns>
    public async Task<IntakeResponse?> AuthorizeAsync(InboundRequest request, string path, string? version, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Record(Grant.None);

        var options = _options();
        var clientAuth = request.Header("Authorization") ?? string.Empty;
        var method = request.Method;

        // The version is part of the key: authorization, and the deprecation carried back with it, is
        // decided per endpoint version.
        var cacheKey = $"epb_auth:{clientAuth}:{path}:{method}:{options.AppName}:{version}";
        if (_cache.Retrieve(cacheKey) is Grant cached)
        {
            _logger.LogDebug("Authorization cache hit for {Method} {Path}", method, path);
            Record(cached);
            return new IntakeResponse(201, null);
        }

        var body = new JsonObject
        {
            ["path"] = path,
            ["http_method"] = method,
            ["client_auth"] = clientAuth,
            ["target_hostname"] = BaseUrlResolver.HostnameOf(request),
            ["application"] = options.AppName,
            ["endpoint_version"] = version,
            ["source_ip"] = SourceIp(request),
            ["uuid"] = RequestStore.GetUuid(),
        };

        IntakeResponse? response;
        try
        {
            response = await _http.PostAsync(options.AuthorizeUrl, IntakeHttp.IntakeHeader(options), body, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            IntakeHttp.LogUnsent(_logger, "Authorization", ex);
            return null;
        }

        if (response is null)
        {
            return null;
        }

        _logger.LogInformation("Authorization response: {Status}", response.StatusCode);
        if (response.StatusCode == 201)
        {
            var grant = GrantFrom(response);
            Record(grant);
            _cache.Store(cacheKey, grant);
        }
        else if (response.StatusCode > 299)
        {
            _logger.LogError("Authorization failed: {Status} - {Body}", response.StatusCode, response.Body);
        }

        return response;
    }

    /// <summary>
    /// Authenticates <paramref name="request"/>: the caller's credential must be valid. Never cached. A 201
    /// records the caller's source application environment on the current request.
    /// </summary>
    /// <param name="request">The incoming request.</param>
    /// <param name="path">The route pattern.</param>
    /// <param name="version">The detected API version, or <c>null</c>.</param>
    /// <param name="ipAddress">Overrides the client address.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Intake's answer, or <c>null</c> when it never answered.</returns>
    public async Task<IntakeResponse?> AuthenticateAsync(InboundRequest request, string path, string? version, string? ipAddress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var options = _options();
        _logger.LogInformation("Authenticating request: {Method} {Path}", request.Method, request.Path);

        var body = new JsonObject
        {
            ["path"] = path,
            ["http_method"] = request.Method,
            ["client_auth"] = request.Header("Authorization"),
            ["application"] = options.AppName,
            ["endpoint_version"] = version,
            ["source_ip"] = ipAddress ?? SourceIp(request),
        };

        IntakeResponse? response;
        try
        {
            response = await _http.PostAsync(options.AuthorizeUrl, IntakeHttp.IntakeHeader(options), body, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            IntakeHttp.LogUnsent(_logger, "Authentication", ex);
            return null;
        }

        if (response is null)
        {
            return null;
        }

        _logger.LogInformation("Authentication response: {Status}", response.StatusCode);
        if (response.StatusCode == 201)
        {
            RequestStore.SetSourceApplicationEnvironmentId(SourceEnvironmentId(Parse(response), response, "Authenticated"));
        }

        if (response.StatusCode > 299)
        {
            _logger.LogError("Authentication failed: {Status} - {Body}", response.StatusCode, response.Body);
        }

        return response;
    }

    /// <summary>The client address: the first <c>X-Forwarded-For</c> hop, else the connection's remote address.</summary>
    internal static string? SourceIp(InboundRequest request)
    {
        var forwarded = request.Header("X-Forwarded-For");
        if (!string.IsNullOrEmpty(forwarded))
        {
            return forwarded.Split(',')[0].Trim();
        }

        return request.RemoteAddress;
    }

    private static void Record(Grant grant)
    {
        RequestStore.SetSourceApplicationEnvironmentId(grant.SourceApplicationEnvironmentId);
        RequestStore.SetSourceOrganizationId(grant.SourceOrganizationId);
        RequestStore.SetDeprecation(grant.Deprecation is null ? null : (JsonObject)grant.Deprecation.DeepClone());
    }

    private Grant GrantFrom(IntakeResponse response)
    {
        var payload = Parse(response);
        var first = FirstGrant(payload);
        string? organization = null;
        if (first is not null && first.TryGetPropertyValue("source_organization_id", out var org) && org is JsonValue v
            && v.TryGetValue<string>(out var orgId) && orgId.Length > 0)
        {
            organization = orgId;
        }

        var deprecation = payload is not null && payload.TryGetPropertyValue("deprecation", out var block) && block is JsonObject d
            ? (JsonObject)d.DeepClone()
            : null;
        return new Grant(SourceEnvironmentId(payload, response, "Authorization granted"), organization, deprecation);
    }

    private string? SourceEnvironmentId(JsonObject? payload, IntakeResponse response, string what)
    {
        var first = FirstGrant(payload);
        if (first is not null && first.TryGetPropertyValue("source_application_environment_id", out var node) && node is JsonValue v
            && v.TryGetValue<string>(out var id) && id.Length > 0)
        {
            return id;
        }

        // A 201 without the id means the contract moved. The request still proceeds; it says so instead.
        _logger.LogError(
            "{What}, but the authorize response has no data[0].source_application_environment_id, so this request's " +
            "responses, logs and errors will not name their caller: {Body}",
            what,
            response.Body);
        return null;
    }

    private static JsonObject? FirstGrant(JsonObject? payload) =>
        payload is not null && payload.TryGetPropertyValue("data", out var data) && data is JsonArray { Count: > 0 } list
            ? list[0] as JsonObject
            : null;

    private static JsonObject? Parse(IntakeResponse response)
    {
        try
        {
            return JsonNode.Parse(response.Body ?? string.Empty) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>What a granted authorization carries forward to the request it decided; the cached value.</summary>
    internal sealed record Grant(string? SourceApplicationEnvironmentId, string? SourceOrganizationId, JsonObject? Deprecation)
    {
        public static readonly Grant None = new(null, null, null);
    }
}
