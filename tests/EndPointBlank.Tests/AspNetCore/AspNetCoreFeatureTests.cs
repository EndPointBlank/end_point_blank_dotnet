using System.Text.Json.Nodes;
using EndPointBlank.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EndPointBlank.Tests.AspNetCore;

public class AspNetCoreFeatureTests
{
    private static List<JsonObject> Rows(StubServer intake, string path) =>
        intake.To(path).SelectMany(c => c.Json["payload"]!.AsArray()).Select(n => n!.AsObject()).ToList();

    [Fact]
    public async Task Registers_route_endpoints_at_startup()
    {
        var intake = new StubServer();
        await using var app = await TestApp.StartAsync(
            TestApp.Filter,
            intake,
            build: b => b.Services.Configure<EndPointBlankAspNetCoreOptions>(o => o.RegisterEndpointsOnStartup = true),
            map: a =>
            {
                a.MapPost("/students/{id:int}", () => "x").WithEndPointBlankVersions("1", "2").WithEndPointBlankVersions("2", "3");
                a.MapMethods("/heads", new[] { "HEAD", "OPTIONS", "PUT" }, () => "x");
            });

        await TestApp.WaitForAsync(() => intake.To("/api/application_updates").Count == 1, "the application update");
        var endpoints = intake.To("/api/application_updates")[0].Json["endpoints"]!.AsArray().Select(e => e!.AsObject()).ToList();
        string Key(JsonObject e) => e["http_method"]!.GetValue<string>() + " " + e["path"]!.GetValue<string>();
        var keys = endpoints.Select(Key).ToList();

        Assert.Contains("GET /students/{id}", keys);
        Assert.Contains("POST /students/{id}", keys);
        Assert.Contains("PUT /heads", keys);
        Assert.DoesNotContain(keys, k => k.StartsWith("HEAD", StringComparison.Ordinal) || k.StartsWith("OPTIONS", StringComparison.Ordinal));
        Assert.Equal(keys.Count, keys.Distinct().Count());
        var post = endpoints.Single(e => Key(e) == "POST /students/{id}");
        Assert.Equal(new[] { "1", "2", "3" }, post["endpoint_versions"]!.AsArray().Select(v => v!.GetValue<string>()));
    }

    [Fact]
    public async Task Does_not_register_when_turned_off_but_can_register_on_demand()
    {
        var intake = new StubServer();
        await using var app = await TestApp.StartAsync(TestApp.Mvc, intake);
        await Task.Delay(100);
        Assert.Empty(intake.To("/api/application_updates"));

        await app.Services.RegisterEndPointBlankEndpointsAsync();
        var keys = intake.To("/api/application_updates")[0].Json["endpoints"]!.AsArray()
            .Select(e => e!["http_method"]!.GetValue<string>() + " " + e["path"]!.GetValue<string>()).ToList();
        Assert.Contains("GET /students/{id}", keys);
        Assert.Contains("GET /org", keys);
    }

    [Fact]
    public void Collect_defaults_to_get_and_reads_version_attributes()
    {
        var endpoint = new RouteEndpoint(
            _ => Task.CompletedTask,
            Microsoft.AspNetCore.Routing.Patterns.RoutePatternFactory.Parse("/things/{id:guid}"),
            0,
            new EndpointMetadataCollection(new EndPointBlankVersionsAttribute("v1"), new EndPointBlankVersionsAttribute("v1", "v2")),
            "things");
        var descriptor = Assert.Single(EndpointRegistrar.Collect(new Endpoint[] { endpoint }));
        Assert.Equal(new EndpointDescriptor("/things/{id}", "GET", descriptor.EndpointVersions), descriptor);
        Assert.Equal(new[] { "v1", "v2" }, descriptor.EndpointVersions);
    }

    [Fact]
    public async Task Authentication_requires_a_valid_credential_and_is_never_cached()
    {
        var intake = new StubServer { Responder = r => r.Path == "/api/authorize" ? StubServer.Json(201, IntakeAuthorize.Granted()) : StubServer.Respond(201, "{}") };
        await using var app = await TestApp.StartAsync(TestApp.Filter, intake, map: a => a.MapGet("/me", () => "me").RequireEndPointBlankAuthentication());
        using var client = app.GetTestClient();
        Assert.Equal("me", await client.GetStringAsync("/me"));
        Assert.Equal("me", await client.GetStringAsync("/me"));
        var calls = intake.To("/api/authorize");
        Assert.Equal(2, calls.Count);
        Assert.False(calls[0].Json.ContainsKey("uuid"));
        Assert.Equal("/me", calls[0].Json["path"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_filter_works_without_the_middleware()
    {
        var intake = new StubServer { Responder = r => StubServer.Respond(403, "{\"error\":\"denied\"}") };
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(TestRuntime.Create(intake));
        builder.Services.AddEndPointBlank(configureAspNetCore: o => o.RegisterEndpointsOnStartup = false);
        await using var app = builder.Build();
        app.MapGet("/x", () => "x").RequireEndPointBlankAuthorization();
        await app.StartAsync();

        var response = await app.GetTestClient().GetAsync("/x");
        Assert.Equal(403, (int)response.StatusCode);
        Assert.Equal("{\"error\":\"Authorization failed: denied\"}", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Captures_the_request_body_and_optionally_the_response_body()
    {
        var intake = new StubServer();
        await using var app = await TestApp.StartAsync(
            TestApp.Filter,
            intake,
            build: b => b.Services.Configure<EndPointBlankAspNetCoreOptions>(o => o.CaptureResponseBody = true),
            map: a => a.MapPost("/echo", async Task<string> (HttpContext c) => await new StreamReader(c.Request.Body).ReadToEndAsync()));
        using var client = app.GetTestClient();
        var response = await client.PostAsync("/echo", new StringContent("{\"name\":\"ada\"}", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal("{\"name\":\"ada\"}", await response.Content.ReadAsStringAsync());
        await TestApp.WaitForAsync(() => intake.To("/api/application_responses").Count == 1, "the response row");

        Assert.Equal("{\"name\":\"ada\"}", Assert.Single(Rows(intake, "/api/application_requests"))["request"]!.GetValue<string>());
        Assert.Equal("{\"name\":\"ada\"}", Assert.Single(Rows(intake, "/api/application_responses"))["body"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_logger_provider_sends_application_logs_and_skips_framework_noise()
    {
        var intake = new StubServer();
        await using var app = await TestApp.StartAsync(
            TestApp.Filter,
            intake,
            build: b => b.Logging.AddEndPointBlank(),
            map: a => a.MapGet("/logged", (ILoggerFactory factory) =>
            {
                factory.CreateLogger("Students").LogWarning("careful {Thing}", "x");
                factory.CreateLogger("Students").LogDebug("debug is below the floor");
                factory.CreateLogger("Microsoft.AspNetCore.Something").LogInformation("framework info");
                return "ok";
            }));
        using var client = app.GetTestClient();
        await client.GetStringAsync("/logged");
        await TestApp.WaitForAsync(() => Rows(intake, "/api/application_logs").Any(r => r["message"]!.GetValue<string>() == "careful x"), "the log row");
        await Task.Delay(100);

        var rows = Rows(intake, "/api/application_logs");
        var row = Assert.Single(rows, r => r["message"]!.GetValue<string>() == "careful x");
        Assert.Equal("warn", row["log_level"]!.GetValue<string>());
        Assert.Equal("Students", row["data"]!["category"]!.GetValue<string>());
        Assert.Equal("/logged", row["stamped_path"]!.GetValue<string>());
        Assert.DoesNotContain(rows, r => r["message"]!.GetValue<string>() is "framework info" or "debug is below the floor");
    }

    [Theory]
    [InlineData("Students", LogLevel.Information, true)]
    [InlineData("Students", LogLevel.Debug, false)]
    [InlineData("Microsoft.AspNetCore.Hosting", LogLevel.Information, false)]
    [InlineData("Microsoft.AspNetCore.Hosting", LogLevel.Warning, true)]
    [InlineData("System.Net.Http", LogLevel.Error, true)]
    [InlineData("EndPointBlank.Writers", LogLevel.Critical, false)]
    [InlineData("Students", LogLevel.None, false)]
    public void Logger_provider_level_floor(string category, LogLevel level, bool enabled) =>
        Assert.Equal(enabled, EndPointBlankLoggerProvider.Enabled(category, level));

    [Theory]
    [InlineData(LogLevel.Trace, "info")]
    [InlineData(LogLevel.Information, "info")]
    [InlineData(LogLevel.Warning, "warn")]
    [InlineData(LogLevel.Error, "error")]
    [InlineData(LogLevel.Critical, "fatal")]
    public void Logger_provider_level_names(LogLevel level, string name) =>
        Assert.Equal(name, EndPointBlankLoggerProvider.LevelName(level));

    [Fact]
    public async Task The_http_client_extension_attaches_tokens()
    {
        var intake = new StubServer
        {
            Responder = _ => StubServer.Json(201, new JsonObject { ["token"] = "tok", ["base_url"] = "https://provider.test", ["expired_at"] = DateTimeOffset.UtcNow.AddHours(1).ToString("o") }),
        };
        var provider = new StubServer { Responder = _ => StubServer.Respond(200, "{}") };
        var services = new ServiceCollection();
        services.AddSingleton(TestRuntime.Create(intake));
        services.AddEndPointBlank();
        services.AddHttpClient("provider").AddEndPointBlankTokens().ConfigurePrimaryHttpMessageHandler(() => provider);
        await using var sp = services.BuildServiceProvider();

        var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("provider");
        await client.GetAsync("https://provider.test/orders");
        Assert.Equal("Bearer tok", provider.Requests[0].Header("Authorization"));
    }

    [Fact]
    public void Add_end_point_blank_builds_the_runtime_from_options()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddEndPointBlank(o =>
        {
            o.AppName = "configured";
            o.CacheTtl = 0;
        }, o => o.CaptureRequestBody = false);
        using var sp = services.BuildServiceProvider();
        Assert.Equal("configured", sp.GetRequiredService<EndPointBlankRuntime>().Options.AppName);
        Assert.Equal(0, sp.GetRequiredService<EndPointBlankRuntime>().Options.CacheTtl);
        Assert.False(sp.GetRequiredService<IOptions<EndPointBlankAspNetCoreOptions>>().Value.CaptureRequestBody);
    }
}
