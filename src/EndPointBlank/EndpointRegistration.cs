using System.Text.Json.Nodes;
using EndPointBlank.Internal;
using Microsoft.Extensions.Logging;

namespace EndPointBlank;

/// <summary>One endpoint to register: its route pattern, method and the API versions it serves.</summary>
/// <param name="Path">The route pattern, normalized with <see cref="RoutePatterns.Normalize"/> (e.g. <c>/students/{id}</c>).</param>
/// <param name="HttpMethod">The HTTP method, upper case.</param>
/// <param name="EndpointVersions">The versions it serves (e.g. <c>["1", "2"]</c>, the number alone, as <see cref="VersionFinder"/> answers it); may be empty.</param>
public sealed record EndpointDescriptor(string Path, string HttpMethod, IReadOnlyList<string> EndpointVersions);

/// <summary>
/// Publishes this application's endpoint list (and declared API versions) to EndPointBlank:
/// <c>POST {BaseUrl}/api/application_updates</c>.
/// </summary>
public sealed class EndpointRegistration
{
    private readonly Func<EndPointBlankOptions> _options;
    private readonly IntakeHttp _http;
    private readonly ILogger _logger;

    internal EndpointRegistration(Func<EndPointBlankOptions> options, IntakeHttp http, ILogger logger)
    {
        _options = options;
        _http = http;
        _logger = logger;
    }

    /// <summary>
    /// Sends the registration. Never throws for a failed or unanswered call (it runs at startup): the
    /// failure is logged and the application carries on.
    /// </summary>
    /// <param name="endpoints">The endpoints.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Intake's answer, or <c>null</c> when it was not sent or never answered.</returns>
    public async Task<IntakeResponse?> RegisterAsync(IEnumerable<EndpointDescriptor> endpoints, CancellationToken cancellationToken = default)
    {
        var options = _options();
        var list = new JsonArray();
        foreach (var endpoint in endpoints ?? Array.Empty<EndpointDescriptor>())
        {
            list.Add(new JsonObject
            {
                ["path"] = endpoint.Path,
                ["http_method"] = endpoint.HttpMethod,
                ["endpoint_versions"] = new JsonArray(endpoint.EndpointVersions.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()),
            });
        }

        var body = new JsonObject
        {
            ["application"] = options.AppName,
            ["hostname"] = Hostname(),
            ["lib_version"] = EndPointBlankSdk.Version,
            ["environment"] = options.Environment,
            ["endpoints"] = list,
            ["app_version"] = options.ApplicationVersion,
        };

        _logger.LogInformation(
            "[EndPointBlank] Sending application update: application={Application} environment={Environment} app_version={AppVersion}",
            options.AppName,
            options.Environment,
            options.ApplicationVersion);

        IntakeResponse? response;
        try
        {
            response = await _http.PostAsync(options.EndpointUpdateUrl, IntakeHttp.IntakeHeader(options), body, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            IntakeHttp.LogUnsent(_logger, "Endpoint update", ex);
            return null;
        }

        if (response is null)
        {
            return null;
        }

        if (response.StatusCode > 299)
        {
            _logger.LogError("Failed to update endpoints: {Status} - {Body}", response.StatusCode, response.Body);
        }
        else
        {
            _logger.LogInformation("Registered {Count} endpoints with EndPointBlank: {Status}", list.Count, response.StatusCode);
        }

        return response;
    }

    private static string Hostname()
    {
        try
        {
            return System.Net.Dns.GetHostName();
        }
        catch (Exception)
        {
            return "localhost";
        }
    }
}
