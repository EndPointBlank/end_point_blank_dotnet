using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace EndPointBlank.Tests.Support;

/// <summary>One request a stub server received.</summary>
public sealed record Recorded(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers, string? Body)
{
    public string Path => Uri.AbsolutePath;

    public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;

    public JsonObject Json => (JsonObject)JsonNode.Parse(Body!)!;
}

/// <summary>
/// An in-process stand-in for an HTTP server: records every request and answers with <see cref="Responder"/>
/// (201 with <c>{}</c> by default). Throwing <see cref="HttpRequestException"/> from the responder simulates
/// a transport failure.
/// </summary>
public sealed class StubServer : HttpMessageHandler
{
    private readonly ConcurrentQueue<Recorded> _requests = new();

    public Func<Recorded, HttpResponseMessage> Responder { get; set; } = _ => Respond(201, "{}");

    public IReadOnlyList<Recorded> Requests => _requests.ToArray();

    public IReadOnlyList<Recorded> To(string path) => Requests.Where(r => r.Path == path).ToList();

    public static HttpResponseMessage Respond(int status, string? body = null, IDictionary<string, string>? headers = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status);
        if (body is not null)
        {
            response.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            if (!response.Headers.TryAddWithoutValidation(name, value))
            {
                response.Content ??= new StringContent(string.Empty);
                response.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }

        return response;
    }

    public static HttpResponseMessage Json(int status, JsonNode body) => Respond(status, body.ToJsonString());

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in request.Headers)
        {
            // Product tokens (User-Agent) go on the wire space-separated; other lists comma-separated.
            headers[h.Key] = string.Join(h.Key == "User-Agent" ? " " : ", ", h.Value);
        }

        string? body = null;
        if (request.Content is not null)
        {
            foreach (var h in request.Content.Headers)
            {
                headers[h.Key] = string.Join(", ", h.Value);
            }

            body = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }

        var recorded = new Recorded(request.Method, request.RequestUri!, headers, body);
        _requests.Enqueue(recorded);
        var response = Responder(recorded);
        response.RequestMessage = request;
        return response;
    }
}

/// <summary>What intake answers a granted <c>POST /api/authorize</c> with (transcribed in the Python suite's intake_authorize.py).</summary>
public static class IntakeAuthorize
{
    public const string SourceEnvironmentId = "0b6f7c1e-3a52-4d8e-9f10-5c2a7e4b9d31";
    public const string SourceOrganizationId = "7d2e9a40-1c6b-4f3e-8a95-3b0c6e2f1d84";

    public static JsonObject Granted(
        string? sourceEnvironmentId = SourceEnvironmentId,
        JsonObject? deprecation = null,
        string? sourceOrganizationId = SourceOrganizationId,
        bool omitOrganization = false)
    {
        var access = new JsonObject
        {
            ["id"] = "gen-1",
            ["source_application_environment_id"] = sourceEnvironmentId,
            ["target_application_environment_id"] = "tgt-env",
            ["inserted_at"] = "2026-01-01T00:00:00Z",
        };
        if (!omitOrganization)
        {
            access["source_organization_id"] = sourceOrganizationId;
        }

        var body = new JsonObject { ["authorized"] = true, ["data"] = new JsonArray(access) };
        if (deprecation is not null)
        {
            body["deprecation"] = deprecation;
        }

        return body;
    }
}

public static class TestRuntime
{
    public static EndPointBlankOptions Options(Action<EndPointBlankOptions>? configure = null)
    {
        var options = new EndPointBlankOptions
        {
            EnvironmentReader = _ => null,
            ClientId = "client",
            ClientSecret = "secret",
            BaseUrl = "https://intake.test",
            LogBaseUrl = "https://log.test",
            AppName = "students-api",
            Environment = "test",
        };
        configure?.Invoke(options);
        return options;
    }

    public static EndPointBlankRuntime Create(StubServer intake, Action<EndPointBlankOptions>? configure = null, TimeProvider? time = null)
    {
        var runtime = new EndPointBlankRuntime(Options(configure), intakeHandler: intake, timeProvider: time)
        {
            IntakeRetryDelay = (_, _) => Task.CompletedTask,
        };
        return runtime;
    }

    public static InboundRequest Request(
        string method = "GET",
        string path = "/students/5",
        string? authorization = "Basic Y2xpZW50",
        string? remote = "10.0.0.1",
        IDictionary<string, string>? headers = null)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = "students.test" };
        if (authorization is not null)
        {
            all["Authorization"] = authorization;
        }

        foreach (var (k, v) in headers ?? new Dictionary<string, string>())
        {
            all[k] = v;
        }

        return new InboundRequest(method, path, all) { RemoteAddress = remote, Scheme = "https", ServerName = "students.test", ServerPort = 443 };
    }
}
