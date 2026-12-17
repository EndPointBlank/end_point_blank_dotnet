using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace EndPointBlank.Internal;

/// <summary>
/// POSTs JSON to EndPointBlank's intake and log planes. Every call carries this service's own Basic
/// credential (intake already holds it) and <c>x-epb-sdk: dotnet/&lt;version&gt;</c>.
/// </summary>
internal sealed class IntakeHttp : IDisposable
{
    internal const int Attempts = 3;
    internal static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);
    internal static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(8);
    internal static readonly TimeSpan RetryPause = TimeSpan.FromMilliseconds(200);

    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly ILogger _logger;

    public IntakeHttp(HttpMessageHandler? handler, ILogger logger)
    {
        _logger = logger;
        if (handler is null)
        {
            _client = new HttpClient(new SocketsHttpHandler { ConnectTimeout = ConnectTimeout, PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
        }
        else
        {
            _client = new HttpClient(handler, disposeHandler: false);
        }

        _client.Timeout = Timeout.InfiniteTimeSpan;
        _ownsClient = true;
    }

    /// <summary>The pause between attempts. Replaced in tests.</summary>
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    /// <summary>The <c>x-epb-sdk</c> value sent on every call to intake.</summary>
    public static string SdkHeader => "dotnet/" + EndPointBlankSdk.Version;

    /// <summary>
    /// The Basic header for calls to EndPointBlank's own intake only. Never for a provider.
    /// </summary>
    /// <exception cref="ConfigurationException">When the client ID or secret is unset or empty.</exception>
    public static string IntakeHeader(EndPointBlankOptions options)
    {
        var clientId = options.ClientId;
        var clientSecret = options.ClientSecret;
        var missing = new List<string>();
        if (string.IsNullOrEmpty(clientId))
        {
            missing.Add("client_id");
        }

        if (string.IsNullOrEmpty(clientSecret))
        {
            missing.Add("client_secret");
        }

        if (missing.Count > 0)
        {
            throw new ConfigurationException(
                $"EndPointBlank is missing {string.Join(" and ", missing)}: set it with EndPointBlankOptions.ClientId / " +
                "ClientSecret or ENDPOINTBLANK_CLIENT_ID / ENDPOINTBLANK_CLIENT_SECRET. The SDK cannot authenticate " +
                "to its intake without both.");
        }

        return "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(clientId + ":" + clientSecret));
    }

    /// <summary>
    /// POSTs <paramref name="body"/> as JSON. Answers <c>null</c> when the request never completed
    /// (a refused or dropped connection, DNS/TLS failure or timeout, three times). Any other error — a
    /// malformed URL or header — is a bug no retry fixes, and propagates.
    /// </summary>
    public async Task<IntakeResponse?> PostAsync(string url, string authHeader, JsonObject body, CancellationToken cancellationToken = default)
    {
        var json = body.ToJsonString();
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Authorization = AuthenticationHeaderValue.Parse(authHeader);
            request.Headers.Add("x-epb-sdk", SdkHeader);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            using var attemptTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptTimeout.CancelAfter(AttemptTimeout);
            try
            {
                using var response = await _client.SendAsync(request, attemptTimeout.Token).ConfigureAwait(false);
                var text = await response.Content.ReadAsStringAsync(attemptTimeout.Token).ConfigureAwait(false);
                return new IntakeResponse((int)response.StatusCode, text);
            }
            catch (Exception ex) when (IsTransportError(ex, cancellationToken))
            {
                _logger.LogError("HTTP POST to {Url} failed (attempt {Attempt}/{Attempts}): {Error}", url, attempt, Attempts, ex.GetType().Name);
                if (attempt < Attempts)
                {
                    await Delay(RetryPause, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// What a request that never completed raises: a connection, DNS, TLS or proxy failure, a timeout, or
    /// a body cut off mid-stream. A cancellation the caller asked for is not one.
    /// </summary>
    internal static bool IsTransportError(Exception ex, CancellationToken callerToken) => ex switch
    {
        HttpRequestException => true,
        IOException => true,
        OperationCanceledException => !callerToken.IsCancellationRequested,
        _ => false,
    };

    /// <summary>
    /// Logs an intake call on a request, boot or background path that raised instead of answering. A
    /// <see cref="ConfigurationException"/>'s text is the SDK's own; anything else is named by class only,
    /// because a header-parsing error can quote the credential.
    /// </summary>
    public static void LogUnsent(ILogger logger, string what, Exception ex)
    {
        if (ex is ConfigurationException)
        {
            logger.LogError("{What} not sent to EndPointBlank: {Message}", what, ex.Message);
        }
        else
        {
            logger.LogError("{What} to EndPointBlank failed unexpectedly ({Type})", what, ex.GetType().Name);
        }
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
    }
}
