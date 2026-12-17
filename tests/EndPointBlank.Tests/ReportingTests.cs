using System.Text.Json.Nodes;
using EndPointBlank.Masking;
using EndPointBlank.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace EndPointBlank.Tests;

public class ReportingTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static (StubServer, EndPointBlankRuntime) Create(Action<EndPointBlankOptions>? configure = null)
    {
        var intake = new StubServer();
        return (intake, TestRuntime.Create(intake, configure, new FakeTimeProvider(Now)));
    }

    private static JsonObject OnlyPayload(StubServer intake, string path)
    {
        var call = Assert.Single(intake.To(path));
        var payload = Assert.IsType<JsonArray>(call.Json["payload"]);
        return Assert.IsType<JsonObject>(Assert.Single(payload));
    }

    [Fact]
    public async Task Request_row_names_the_request_and_drops_credentials()
    {
        var (intake, runtime) = Create();
        var request = new InboundRequest("POST", "/v2/students", new Dictionary<string, string>
        {
            ["Host"] = "api.example.com",
            ["Authorization"] = "Bearer secret",
            ["Cookie"] = "s=1",
            ["Accept"] = "application/json",
            ["X-Request-Id"] = "req-1",
        })
        { Scheme = "https", ServerPort = 443, Body = "{\"name\":\"x\"}" };

        using (RequestStore.Begin(request))
        {
            await runtime.Requests.WriteAsync();
        }

        var row = OnlyPayload(intake, "/api/application_requests");
        Assert.Equal("students-api", row["app_name"]!.GetValue<string>());
        Assert.Equal("test", row["env"]!.GetValue<string>());
        Assert.Equal("req-1", row["uuid"]!.GetValue<string>());
        Assert.Equal("/v2/students", row["path"]!.GetValue<string>());
        Assert.Equal("POST", row["http_method"]!.GetValue<string>());
        Assert.Equal("2", row["endpoint_version"]!.GetValue<string>());
        Assert.Equal("{\"name\":\"x\"}", row["request"]!.GetValue<string>());
        Assert.Equal(Now, DateTimeOffset.Parse(row["sent_at"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("https", row["scheme"]!.GetValue<string>());
        Assert.Equal("api.example.com", row["host"]!.GetValue<string>());
        Assert.False(row.ContainsKey("port"));
        var headers = row["headers"]!.AsObject();
        Assert.False(headers.ContainsKey("Authorization"));
        Assert.False(headers.ContainsKey("Cookie"));
        Assert.Equal("application/json", headers["Accept"]!.GetValue<string>());
    }

    [Fact]
    public async Task Request_row_is_not_written_outside_a_request()
    {
        var (intake, runtime) = Create();
        await runtime.Requests.WriteAsync();
        Assert.Empty(intake.Requests);
    }

    [Fact]
    public async Task Response_row_names_the_route_caller_and_truncates_the_body()
    {
        var (intake, runtime) = Create();
        using (RequestStore.Begin(TestRuntime.Request("PUT")))
        {
            var state = RequestStore.Current!;
            state.RoutePattern = "/students/{id}";
            RequestStore.SetSourceApplicationEnvironmentId("src-env");
            await runtime.Responses.WriteAsync(
                204,
                new[] { new KeyValuePair<string, string>("Set-Cookie", "x"), new KeyValuePair<string, string>("Content-Type", "text/plain") },
                new string('b', 2000),
                new Dictionary<string, object?> { ["k"] = 1 });
        }

        var row = OnlyPayload(intake, "/api/application_responses");
        Assert.Equal(204, row["status"]!.GetValue<int>());
        Assert.Equal("/students/{id}", row["route"]!.GetValue<string>());
        Assert.Equal("PUT", row["method"]!.GetValue<string>());
        Assert.Equal("src-env", row["source_application_environment_id"]!.GetValue<string>());
        Assert.Equal(new string('b', 1024) + "...", row["body"]!.GetValue<string>());
        Assert.Equal(1, row["data"]!["k"]!.GetValue<int>());
        Assert.False(row["headers"]!.AsObject().ContainsKey("Set-Cookie"));
    }

    [Fact]
    public async Task Error_row_carries_the_stacktrace_and_the_stamped_request()
    {
        var (intake, runtime) = Create();
        Exception thrown;
        try
        {
            throw new InvalidOperationException("boom");
        }
        catch (InvalidOperationException ex)
        {
            thrown = ex;
        }

        using (RequestStore.Begin(TestRuntime.Request("POST", "/students")))
        {
            RequestStore.SetSourceApplicationEnvironmentId("src-env");
            await runtime.Errors.ReportAsync(thrown);
        }

        var row = OnlyPayload(intake, "/api/application_errors");
        Assert.Equal("boom", row["message"]!.GetValue<string>());
        Assert.Contains(row["stacktrace"]!.AsArray(), l => l!.GetValue<string>().Contains(nameof(Error_row_carries_the_stacktrace_and_the_stamped_request), StringComparison.Ordinal));
        Assert.Equal("/students", row["stamped_path"]!.GetValue<string>());
        Assert.Equal("POST", row["stamped_http_method"]!.GetValue<string>());
        Assert.Equal("src-env", row["source_application_environment_id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Error_outside_a_request_mints_a_uuid()
    {
        var (intake, runtime) = Create();
        await runtime.Errors.ReportAsync(new InvalidOperationException("x"));
        var row = OnlyPayload(intake, "/api/application_errors");
        Assert.True(Guid.TryParse(row["uuid"]!.GetValue<string>(), out _));
        Assert.Null(row["stamped_path"]);
    }

    [Theory]
    [InlineData("info")]
    [InlineData("warn")]
    [InlineData("error")]
    [InlineData("fatal")]
    public async Task Log_rows_carry_their_level(string level)
    {
        var (intake, runtime) = Create();
        Task task = level switch
        {
            "info" => runtime.Logs.InfoAsync("m", new Dictionary<string, object?> { ["a"] = "b" }),
            "warn" => runtime.Logs.WarnAsync("m"),
            "error" => runtime.Logs.ErrorAsync("m"),
            _ => runtime.Logs.FatalAsync("m"),
        };
        await task;
        var row = OnlyPayload(intake, "/api/application_logs");
        Assert.Equal(level, row["log_level"]!.GetValue<string>());
        Assert.Equal("m", row["message"]!.GetValue<string>());
        Assert.Equal("students-api", row["app_name"]!.GetValue<string>());
    }

    [Fact]
    public async Task Masking_rules_apply_to_request_response_and_error_rows()
    {
        var rules = new[]
        {
            new MaskingRule { Target = MaskingTargets.RequestBody, Path = "$.ssn", ReplacementValue = "***" },
            new MaskingRule { Target = MaskingTargets.Path, Regex = @"\d+", ReplacementValue = "N" },
            new MaskingRule { Target = MaskingTargets.ResponseBody, Regex = "secret", ReplacementValue = "x" },
            new MaskingRule { Target = MaskingTargets.ErrorMessage, Regex = "secret", ReplacementValue = "x" },
        };
        var (intake, runtime) = Create(o => o.MaskingRules = rules);
        var request = new InboundRequest("POST", "/students/42") { Body = "{\"ssn\":\"123\"}" };
        using (RequestStore.Begin(request))
        {
            await runtime.Requests.WriteAsync();
            await runtime.Responses.WriteAsync(200, body: "the secret");
            await runtime.Errors.ReportAsync(new InvalidOperationException("a secret"));
        }

        var row = OnlyPayload(intake, "/api/application_requests");
        Assert.Equal("/students/N", row["path"]!.GetValue<string>());
        Assert.Equal("***", JsonNode.Parse(row["request"]!.GetValue<string>())!["ssn"]!.GetValue<string>());
        Assert.Equal("the x", OnlyPayload(intake, "/api/application_responses")["body"]!.GetValue<string>());
        Assert.Equal("a x", OnlyPayload(intake, "/api/application_errors")["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_mask_hook_runs_last()
    {
        var (intake, runtime) = Create(o => o.MaskHook = (payload, type) =>
        {
            payload["hooked"] = type;
            return payload;
        });
        using (RequestStore.Begin(TestRuntime.Request()))
        {
            await runtime.Requests.WriteAsync();
        }

        Assert.Equal("request", OnlyPayload(intake, "/api/application_requests")["hooked"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_failed_write_never_throws()
    {
        var (intake, runtime) = Create();
        intake.Responder = _ => throw new HttpRequestException("down");
        await runtime.Logs.InfoAsync("x");
        intake.Responder = _ => StubServer.Respond(500, "nope");
        await runtime.Logs.InfoAsync("x");
        intake.Responder = _ => throw new InvalidOperationException("bug");
        await runtime.Logs.InfoAsync("x");
        Assert.Equal(3 + 1 + 1, intake.Requests.Count);
    }

    [Fact]
    public async Task A_missing_credential_does_not_throw_from_a_writer()
    {
        var (intake, runtime) = Create(o => o.ClientSecret = null);
        await runtime.Logs.InfoAsync("x");
        Assert.Empty(intake.Requests);
    }

    [Fact]
    public async Task Delayed_mode_batches_payloads_until_flushed()
    {
        var (intake, runtime) = Create(o =>
        {
            o.LogMode = LogMode.Delayed;
            o.WorkerCount = 1;
        });
        for (var i = 0; i < 10; i++)
        {
            await runtime.Logs.InfoAsync("m" + i);
        }

        await runtime.FlushAsync();
        var calls = intake.To("/api/application_logs");
        Assert.All(calls, c => Assert.InRange(c.Json["payload"]!.AsArray().Count, 1, 4));
        var messages = calls.SelectMany(c => c.Json["payload"]!.AsArray()).Select(p => p!["message"]!.GetValue<string>()).ToList();
        Assert.Equal(Enumerable.Range(0, 10).Select(i => "m" + i).OrderBy(x => x), messages.OrderBy(x => x));
        await runtime.DisposeAsync();
    }

    [Fact]
    public async Task Delayed_mode_returns_before_the_send()
    {
        var gate = new TaskCompletionSource();
        var intake = new StubServer();
        intake.Responder = _ =>
        {
            gate.Task.Wait();
            return StubServer.Respond(201, "{}");
        };
        await using var runtime = TestRuntime.Create(intake, o => o.LogMode = LogMode.Delayed);
        await runtime.Logs.InfoAsync("m").WaitAsync(TimeSpan.FromSeconds(5));
        gate.SetResult();
        await runtime.FlushAsync();
        Assert.Single(intake.Requests);
    }
}

public class EndpointRegistrationTests
{
    [Fact]
    public async Task Sends_the_application_update_body()
    {
        var intake = new StubServer();
        using var runtime = TestRuntime.Create(intake, o => o.ApplicationVersion = "1.2.3");
        var response = await runtime.Endpoints.RegisterAsync(new[]
        {
            new EndpointDescriptor("/students/{id}", "GET", new[] { "1", "2" }),
            new EndpointDescriptor("/students", "POST", Array.Empty<string>()),
        });

        Assert.Equal(201, response!.StatusCode);
        var call = Assert.Single(intake.Requests);
        Assert.Equal("https://intake.test/api/application_updates", call.Uri.ToString());
        var body = call.Json;
        Assert.Equal("students-api", body["application"]!.GetValue<string>());
        Assert.Equal("test", body["environment"]!.GetValue<string>());
        Assert.Equal(EndPointBlankSdk.Version, body["lib_version"]!.GetValue<string>());
        Assert.Equal("1.2.3", body["app_version"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(body["hostname"]!.GetValue<string>()));
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("[{\"path\":\"/students/{id}\",\"http_method\":\"GET\",\"endpoint_versions\":[\"1\",\"2\"]},{\"path\":\"/students\",\"http_method\":\"POST\",\"endpoint_versions\":[]}]"),
            body["endpoints"]));
    }

    [Fact]
    public async Task A_failure_is_logged_not_thrown()
    {
        var intake = new StubServer { Responder = _ => throw new HttpRequestException("down") };
        using var runtime = TestRuntime.Create(intake);
        Assert.Null(await runtime.Endpoints.RegisterAsync(Array.Empty<EndpointDescriptor>()));
    }
}

public class RequestPlumbingTests
{
    [Fact]
    public void Request_store_is_scoped_and_isolated()
    {
        Assert.Null(RequestStore.Current);
        using (RequestStore.Begin(new InboundRequest("GET", "/a", new Dictionary<string, string> { ["X-Request-Id"] = "r1" })))
        {
            Assert.Equal("r1", RequestStore.GetUuid());
            RequestStore.SetSourceOrganizationId("org");
            using (RequestStore.Begin(new InboundRequest("GET", "/b")))
            {
                Assert.Null(RequestStore.GetSourceOrganizationId());
                Assert.True(Guid.TryParse(RequestStore.GetUuid(), out _));
            }

            Assert.Equal("org", RequestStore.GetSourceOrganizationId());
        }

        Assert.Null(RequestStore.Current);
    }

    [Fact]
    public async Task Request_store_does_not_leak_between_concurrent_requests()
    {
        async Task<string?> Run(string id)
        {
            using var scope = RequestStore.Begin(new InboundRequest("GET", "/", new Dictionary<string, string> { ["X-Request-Id"] = id }));
            RequestStore.SetSourceApplicationEnvironmentId("env-" + id);
            await Task.Delay(20);
            return RequestStore.GetSourceApplicationEnvironmentId();
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Run(i.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        Assert.Equal(Enumerable.Range(0, 20).Select(i => "env-" + i), results);
    }

    [Theory]
    [InlineData("Accept", "application/vnd.acme.v3+json", "3")]
    [InlineData("X-Api-Version", "v2", "2")]
    [InlineData("Content-Type", "application/vnd.acme.v4+json", "4")]
    public void Version_finder_reads_headers(string header, string value, string version) =>
        Assert.Equal(version, VersionFinder.Find(new InboundRequest("GET", "/", new Dictionary<string, string> { [header] = value })));

    [Fact]
    public void Version_finder_reads_query_then_path_and_honours_a_custom_finder()
    {
        Assert.Equal("5", VersionFinder.Find(new InboundRequest("GET", "/x") { QueryString = "?a=1&version=v5" }));
        Assert.Equal("7", VersionFinder.Find(new InboundRequest("GET", "/api/v7/x")));
        Assert.Null(VersionFinder.Find(new InboundRequest("GET", "/x")));
        Assert.Equal("custom", VersionFinder.Find(new InboundRequest("GET", "/v1/x"), new EndPointBlankOptions { VersionFinder = _ => "custom" }));
    }

    [Theory]
    [InlineData("/students/{id:int}", "/students/{id}")]
    [InlineData("students/{id}", "/students/{id}")]
    [InlineData("/a/{slug=default}/{opt?}", "/a/{slug}/{opt}")]
    [InlineData("/files/{*path}", "/files/{path}")]
    [InlineData("/files/{**path}", "/files/{path}")]
    [InlineData("/x/{id:regex(^\\d+$)}", "/x/{id}")]
    [InlineData("/users/<int:user_id>", "/users/{user_id}")]
    [InlineData("", "/")]
    public void Route_patterns_normalize_to_braced_names(string input, string expected) =>
        Assert.Equal(expected, RoutePatterns.Normalize(input));

    [Fact]
    public void Authentication_cache_expires_entries_and_clears_when_disabled()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var runtime = new EndPointBlankRuntime(TestRuntime.Options(o => o.CacheTtl = 10), timeProvider: time);
        var cache = runtime.AuthenticationCache;
        cache.Store("k", "v");
        Assert.True(cache.Exists("k"));
        time.Advance(TimeSpan.FromSeconds(11));
        Assert.False(cache.Exists("k"));

        cache.Store("k", "v");
        runtime.Configure(o => o.CacheTtl = 0);
        Assert.Null(cache.Retrieve("k"));
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void Authentication_cache_is_bounded()
    {
        using var runtime = new EndPointBlankRuntime(TestRuntime.Options());
        for (var i = 0; i < 1100; i++)
        {
            runtime.AuthenticationCache.Store("k" + i, i);
        }

        Assert.Equal(1000, runtime.AuthenticationCache.Count);
        Assert.False(runtime.AuthenticationCache.Exists("k0"));
        Assert.True(runtime.AuthenticationCache.Exists("k1099"));
    }
}
