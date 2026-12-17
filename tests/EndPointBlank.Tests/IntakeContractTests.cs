using System.Text.Json.Nodes;
using EndPointBlank.Tests.Support;

namespace EndPointBlank.Tests;

/// <summary>
/// The names every call that POSTs to intake's <c>/api/authorize</c> must send its request under, asserted
/// against both calls from one list (port of the Python suite's test_intake_param_contract.py).
/// </summary>
public class IntakeContractTests
{
    public static readonly string[] ReadByIntake = { "client_auth", "path", "http_method", "endpoint_version", "source_ip" };
    public static readonly string[] IgnoredByIntake = { "action", "version", "ip_address" };

    public static TheoryData<string, string> Matrix(string[] keys)
    {
        var data = new TheoryData<string, string>();
        foreach (var command in new[] { "authorize", "authenticate" })
        {
            foreach (var key in keys)
            {
                data.Add(command, key);
            }
        }

        return data;
    }

    public static TheoryData<string, string> ReadKeys => Matrix(ReadByIntake);

    public static TheoryData<string, string> IgnoredKeys => Matrix(IgnoredByIntake);

    public static TheoryData<string> Commands => new() { "authorize", "authenticate" };

    private static async Task<Recorded> Send(string command, InboundRequest? request = null, string path = "/students/{id}", string? version = "1")
    {
        var intake = new StubServer { Responder = _ => StubServer.Json(201, IntakeAuthorize.Granted()) };
        using var runtime = TestRuntime.Create(intake);
        request ??= TestRuntime.Request();
        using var scope = RequestStore.Begin(request);
        if (command == "authorize")
        {
            await runtime.Authorizer.AuthorizeAsync(request, path, version);
        }
        else
        {
            await runtime.Authorizer.AuthenticateAsync(request, path, version);
        }

        return Assert.Single(intake.Requests);
    }

    [Theory]
    [MemberData(nameof(ReadKeys))]
    public async Task Sends_every_key_intake_reads(string command, string key) =>
        Assert.True((await Send(command)).Json.ContainsKey(key), $"{command} sends no {key}");

    [Theory]
    [MemberData(nameof(IgnoredKeys))]
    public async Task Sends_no_key_intake_ignores(string command, string key) =>
        Assert.False((await Send(command)).Json.ContainsKey(key), $"{command} sends {key}");

    [Theory]
    [MemberData(nameof(Commands))]
    public async Task Values_carry_what_they_name(string command)
    {
        var request = TestRuntime.Request("DELETE", remote: "203.0.113.7");
        var call = await Send(command, request, "/classes/{class_id}/students", "3");
        var body = call.Json;
        Assert.Equal("DELETE", body["http_method"]!.GetValue<string>());
        Assert.Equal("3", body["endpoint_version"]!.GetValue<string>());
        Assert.Equal("203.0.113.7", body["source_ip"]!.GetValue<string>());
        Assert.Equal("/classes/{class_id}/students", body["path"]!.GetValue<string>());
        Assert.Equal("Basic Y2xpZW50", body["client_auth"]!.GetValue<string>());
        Assert.Equal("students-api", body["application"]!.GetValue<string>());
        Assert.NotEqual(call.Header("Authorization"), body["client_auth"]!.GetValue<string>());
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public async Task Source_ip_is_the_first_forwarded_hop(string command)
    {
        var request = TestRuntime.Request(headers: new Dictionary<string, string> { ["X-Forwarded-For"] = "198.51.100.1, 10.0.0.2" });
        Assert.Equal("198.51.100.1", (await Send(command, request)).Json["source_ip"]!.GetValue<string>());
    }

    [Fact]
    public async Task Both_post_to_the_same_url_with_the_same_spelling()
    {
        var authorize = await Send("authorize");
        var authenticate = await Send("authenticate");
        Assert.Equal("https://intake.test/api/authorize", authorize.Uri.ToString());
        Assert.Equal(authorize.Uri, authenticate.Uri);
        foreach (var key in ReadByIntake)
        {
            Assert.True(JsonNode.DeepEquals(authorize.Json[key], authenticate.Json[key]), key);
        }
    }

    [Fact]
    public async Task Authorize_also_sends_the_target_hostname_and_the_request_uuid()
    {
        var request = TestRuntime.Request(headers: new Dictionary<string, string> { ["X-Request-Id"] = "req-42", ["Host"] = "Students.Test:8443" });
        var body = (await Send("authorize", request)).Json;
        Assert.Equal("students.test", body["target_hostname"]!.GetValue<string>());
        Assert.Equal("req-42", body["uuid"]!.GetValue<string>());
    }

    [Fact]
    public async Task Every_intake_call_carries_basic_auth_json_and_the_sdk_header()
    {
        var intake = new StubServer
        {
            Responder = r => r.Path == "/api/access_token"
                ? StubServer.Json(201, new JsonObject { ["token"] = "t", ["base_url"] = "https://api.example.com", ["expired_at"] = DateTimeOffset.UtcNow.AddHours(1).ToString("o") })
                : StubServer.Json(201, IntakeAuthorize.Granted()),
        };
        using var runtime = TestRuntime.Create(intake);
        var request = TestRuntime.Request();
        using (RequestStore.Begin(request))
        {
            await runtime.Authorizer.AuthorizeAsync(request, "/a", null);
            await runtime.Authorizer.AuthenticateAsync(request, "/a", null);
            await runtime.Requests.WriteAsync();
            await runtime.Responses.WriteAsync(200);
            await runtime.Errors.ReportAsync(new InvalidOperationException("x"));
            await runtime.Logs.InfoAsync("hello");
        }

        await runtime.AccessTokens.TokenAsync("https://api.example.com");
        await runtime.Endpoints.RegisterAsync(new[] { new EndpointDescriptor("/a", "GET", Array.Empty<string>()) });

        var paths = intake.Requests.Select(r => r.Uri.ToString()).ToList();
        Assert.Equal(
            new[]
            {
                "https://intake.test/api/authorize",
                "https://intake.test/api/authorize",
                "https://log.test/api/application_requests",
                "https://log.test/api/application_responses",
                "https://log.test/api/application_errors",
                "https://log.test/api/application_logs",
                "https://intake.test/api/access_token",
                "https://intake.test/api/application_updates",
            },
            paths);

        var basic = "Basic " + Convert.ToBase64String("client:secret"u8.ToArray());
        foreach (var call in intake.Requests)
        {
            Assert.Equal(HttpMethod.Post, call.Method);
            Assert.Equal(basic, call.Header("Authorization"));
            Assert.Equal("dotnet/" + EndPointBlankSdk.Version, call.Header("x-epb-sdk"));
            Assert.StartsWith("application/json", call.Header("Content-Type"));
        }
    }
}

public class IntakeAuthorizerTests
{
    private static (StubServer, EndPointBlankRuntime) Create(Func<Recorded, HttpResponseMessage> responder, Action<EndPointBlankOptions>? configure = null)
    {
        var intake = new StubServer { Responder = responder };
        return (intake, TestRuntime.Create(intake, configure));
    }

    [Fact]
    public async Task A_grant_records_caller_organization_and_deprecation_on_the_request()
    {
        var deprecation = new JsonObject { ["deprecated_at"] = "2026-01-01T00:00:00Z", ["sunset_at"] = "2026-11-11T11:11:11Z" };
        var (_, runtime) = Create(_ => StubServer.Json(201, IntakeAuthorize.Granted(deprecation: deprecation)));
        var request = TestRuntime.Request();
        using var scope = RequestStore.Begin(request);

        var response = await runtime.Authorizer.AuthorizeAsync(request, "/students/{id}", "1");

        Assert.Equal(201, response!.StatusCode);
        Assert.Equal(IntakeAuthorize.SourceEnvironmentId, RequestStore.GetSourceApplicationEnvironmentId());
        Assert.Equal(IntakeAuthorize.SourceOrganizationId, RequestStore.GetSourceOrganizationId());
        Assert.True(JsonNode.DeepEquals(deprecation, RequestStore.GetDeprecation()));
    }

    [Fact]
    public async Task An_older_intake_without_an_organization_records_none()
    {
        var (_, runtime) = Create(_ => StubServer.Json(201, IntakeAuthorize.Granted(omitOrganization: true)));
        var request = TestRuntime.Request();
        using var scope = RequestStore.Begin(request);
        await runtime.Authorizer.AuthorizeAsync(request, "/a", null);
        Assert.Equal(IntakeAuthorize.SourceEnvironmentId, RequestStore.GetSourceApplicationEnvironmentId());
        Assert.Null(RequestStore.GetSourceOrganizationId());
    }

    [Fact]
    public async Task A_cache_hit_answers_201_without_calling_intake_and_still_names_the_caller()
    {
        var deprecation = new JsonObject { ["deprecated_at"] = "2026-01-01T00:00:00Z" };
        var (intake, runtime) = Create(_ => StubServer.Json(201, IntakeAuthorize.Granted(deprecation: deprecation)));
        var request = TestRuntime.Request();
        using (RequestStore.Begin(request))
        {
            await runtime.Authorizer.AuthorizeAsync(request, "/a", "1");
        }

        using (RequestStore.Begin(request))
        {
            Assert.Null(RequestStore.GetSourceApplicationEnvironmentId());
            var hit = await runtime.Authorizer.AuthorizeAsync(request, "/a", "1");
            Assert.Equal(new IntakeResponse(201, null), hit);
            Assert.Equal(IntakeAuthorize.SourceEnvironmentId, RequestStore.GetSourceApplicationEnvironmentId());
            Assert.Equal(IntakeAuthorize.SourceOrganizationId, RequestStore.GetSourceOrganizationId());
            Assert.True(JsonNode.DeepEquals(deprecation, RequestStore.GetDeprecation()));
        }

        Assert.Single(intake.Requests);
    }

    [Theory]
    [InlineData("Basic b3RoZXI=", "/a", "GET", "1")]
    [InlineData("Basic Y2xpZW50", "/b", "GET", "1")]
    [InlineData("Basic Y2xpZW50", "/a", "POST", "1")]
    [InlineData("Basic Y2xpZW50", "/a", "GET", "2")]
    public async Task The_cache_is_keyed_on_credential_path_method_and_version(string auth, string path, string method, string version)
    {
        var (intake, runtime) = Create(_ => StubServer.Json(201, IntakeAuthorize.Granted()));
        await runtime.Authorizer.AuthorizeAsync(TestRuntime.Request(), "/a", "1");
        await runtime.Authorizer.AuthorizeAsync(TestRuntime.Request(method, authorization: auth), path, version);
        Assert.Equal(2, intake.Requests.Count);
    }

    [Fact]
    public async Task Refusals_and_failures_are_never_cached()
    {
        var status = 403;
        var (intake, runtime) = Create(_ => status == 0 ? throw new HttpRequestException("down") : StubServer.Respond(status, "{\"error\":\"no grant\"}"));
        Assert.Equal(403, (await runtime.Authorizer.AuthorizeAsync(TestRuntime.Request(), "/a", null))!.StatusCode);
        Assert.Equal(403, (await runtime.Authorizer.AuthorizeAsync(TestRuntime.Request(), "/a", null))!.StatusCode);
        status = 0;
        Assert.Null(await runtime.Authorizer.AuthorizeAsync(TestRuntime.Request(), "/a", null));
        Assert.Equal(2 + 3, intake.Requests.Count);
    }

    [Fact]
    public async Task A_refusal_clears_a_grant_recorded_earlier_in_the_request()
    {
        var granted = true;
        var (_, runtime) = Create(_ => granted ? StubServer.Json(201, IntakeAuthorize.Granted()) : StubServer.Respond(403, "{}"));
        var request = TestRuntime.Request();
        using var scope = RequestStore.Begin(request);
        await runtime.Authorizer.AuthorizeAsync(request, "/a", null);
        granted = false;
        await runtime.Authorizer.AuthorizeAsync(request, "/b", null);
        Assert.Null(RequestStore.GetSourceApplicationEnvironmentId());
        Assert.Null(RequestStore.GetSourceOrganizationId());
    }

    [Fact]
    public async Task Cache_ttl_zero_disables_caching()
    {
        var (intake, runtime) = Create(_ => StubServer.Json(201, IntakeAuthorize.Granted()), o => o.CacheTtl = 0);
        await runtime.Authorizer.AuthorizeAsync(TestRuntime.Request(), "/a", null);
        await runtime.Authorizer.AuthorizeAsync(TestRuntime.Request(), "/a", null);
        Assert.Equal(2, intake.Requests.Count);
        Assert.Equal(0, runtime.AuthenticationCache.Count);
    }

    [Fact]
    public async Task Authenticate_is_never_cached()
    {
        var (intake, runtime) = Create(_ => StubServer.Json(201, IntakeAuthorize.Granted()));
        var request = TestRuntime.Request();
        using var scope = RequestStore.Begin(request);
        await runtime.Authorizer.AuthenticateAsync(request, "/a", null);
        await runtime.Authorizer.AuthenticateAsync(request, "/a", null);
        Assert.Equal(2, intake.Requests.Count);
        Assert.Equal(IntakeAuthorize.SourceEnvironmentId, RequestStore.GetSourceApplicationEnvironmentId());
    }

    [Fact]
    public async Task Authenticate_takes_an_explicit_ip_address()
    {
        var (intake, runtime) = Create(_ => StubServer.Json(201, IntakeAuthorize.Granted()));
        await runtime.Authorizer.AuthenticateAsync(TestRuntime.Request(), "/a", null, "192.0.2.9");
        Assert.Equal("192.0.2.9", intake.Requests[0].Json["source_ip"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_missing_credential_is_unsent_not_thrown()
    {
        var (intake, runtime) = Create(_ => StubServer.Respond(201), o => o.ClientId = null);
        Assert.Null(await runtime.Authorizer.AuthorizeAsync(TestRuntime.Request(), "/a", null));
        Assert.Empty(intake.Requests);
    }
}

public class UnauthorizedExceptionTests
{
    [Fact]
    public void No_answer_is_a_503_not_a_401()
    {
        var ex = UnauthorizedException.From(null, "Authorization");
        Assert.Equal(503, ex.StatusCode);
        Assert.Equal("Authorization failed: Authorization service unavailable", ex.Message);
    }

    [Theory]
    [InlineData(403, "{\"error\":\"no grant\"}", "Authentication failed: no grant")]
    [InlineData(401, "plain text", "Authentication failed: plain text")]
    [InlineData(429, "{\"other\":1}", "Authentication failed: {\"other\":1}")]
    [InlineData(400, "{\"error\":{\"code\":1}}", "Authentication failed: {\"code\":1}")]
    public void The_reason_is_the_error_field_else_the_body(int status, string body, string message)
    {
        var ex = UnauthorizedException.From(new IntakeResponse(status, body), "Authentication");
        Assert.Equal(status, ex.StatusCode);
        Assert.Equal(message, ex.Message);
    }

    [Fact]
    public void Defaults_to_401() => Assert.Equal(401, new UnauthorizedException("x").StatusCode);
}
