using EndPointBlank.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace EndPointBlank.Tests.AspNetCore;

/// <summary>Attribute metadata on a minimal API endpoint must never fail open.</summary>
public class PipelineValidationTests
{
    private static readonly Func<Recorded, HttpResponseMessage> Refuse = r =>
        r.Path == "/api/authorize" ? StubServer.Respond(403, "{\"error\":\"denied\"}") : StubServer.Respond(201, "{}");

    private static WebApplication Build(StubServer intake, Action<WebApplicationBuilder>? build = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(TestRuntime.Create(intake));
        builder.Services.AddEndPointBlank(configureAspNetCore: o => o.RegisterEndpointsOnStartup = false);
        build?.Invoke(builder);
        return builder.Build();
    }

    [Fact]
    public async Task An_attribute_protected_minimal_endpoint_without_the_middleware_refuses_to_start()
    {
        await using var app = Build(new StubServer { Responder = Refuse });
        app.MapGet("/secret", () => "secret").WithMetadata(new EndPointBlankAuthorizedAttribute());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync());
        Assert.Contains("UseEndPointBlank()", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_attribute_on_the_delegate_itself_is_detected_too()
    {
        await using var app = Build(new StubServer { Responder = Refuse });
        app.MapGet("/secret", [EndPointBlankAuthenticated] () => "secret");

        await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync());
    }

    [Fact]
    public async Task Use_routing_after_the_middleware_refuses_to_start()
    {
        await using var app = Build(new StubServer { Responder = Refuse });
        app.UseEndPointBlank();
        app.UseRouting();
        app.MapGet("/secret", () => "secret").WithMetadata(new EndPointBlankAuthorizedAttribute());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync());
        Assert.Contains("UseRouting()", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Use_routing_before_the_middleware_starts_and_enforces_the_attribute()
    {
        var intake = new StubServer { Responder = Refuse };
        await using var app = Build(intake);
        app.UseRouting();
        app.UseEndPointBlank();
        app.MapGet("/secret", () => "secret").WithMetadata(new EndPointBlankAuthorizedAttribute());
        await app.StartAsync();

        var response = await app.GetTestClient().GetAsync("/secret");
        Assert.Equal(403, (int)response.StatusCode);
    }

    [Fact]
    public async Task The_middleware_only_in_a_map_branch_refuses_to_start()
    {
        await using var app = Build(new StubServer { Responder = Refuse });
        app.Map("/other", b => b.UseEndPointBlank());
        app.MapGet("/secret", () => "secret").WithMetadata(new EndPointBlankAuthorizedAttribute());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync());
        Assert.Contains("branch", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_middleware_only_in_a_use_when_branch_refuses_to_start()
    {
        await using var app = Build(new StubServer { Responder = Refuse });
        app.UseWhen(c => c.Request.Path.StartsWithSegments("/api"), b => b.UseEndPointBlank());
        app.MapGet("/secret", () => "secret").WithMetadata(new EndPointBlankAuthorizedAttribute());

        await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync());
    }

    [Fact]
    public async Task The_middleware_in_a_branch_and_on_the_main_pipeline_starts_and_enforces()
    {
        await using var app = Build(new StubServer { Responder = Refuse });
        app.UseWhen(c => c.Request.Path.StartsWithSegments("/api"), b => b.UseEndPointBlank());
        app.UseEndPointBlank();
        app.MapGet("/secret", () => "secret").WithMetadata(new EndPointBlankAuthorizedAttribute());
        await app.StartAsync();

        Assert.Equal(403, (int)(await app.GetTestClient().GetAsync("/secret")).StatusCode);
    }

    [Fact]
    public async Task Endpoint_filters_and_mvc_attributes_need_no_middleware()
    {
        await using var app = Build(
            new StubServer { Responder = Refuse },
            b => b.Services.AddControllers().AddApplicationPart(typeof(StudentsController).Assembly));
        app.MapGet("/filtered", () => "x").RequireEndPointBlankAuthorization();
        app.MapControllers();

        await app.StartAsync();
        Assert.Equal(403, (int)(await app.GetTestClient().GetAsync("/filtered")).StatusCode);
        Assert.Equal(403, (int)(await app.GetTestClient().GetAsync("/students/1")).StatusCode);
    }

    [Fact]
    public async Task A_cors_preflight_is_not_refused_when_the_middleware_comes_before_use_cors()
    {
        var intake = new StubServer { Responder = Refuse };
        await using var app = Build(intake, b => b.Services.AddCors(o => o.AddPolicy("web", p => p.WithOrigins("https://web.test").AllowAnyHeader().AllowAnyMethod())));
        app.UseRouting();
        app.UseEndPointBlank();
        app.UseCors();
        app.MapGet("/secret", () => "secret").WithMetadata(new EndPointBlankAuthorizedAttribute()).RequireCors("web");
        await app.StartAsync();
        var client = app.GetTestClient();

        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/secret");
        preflight.Headers.Add("Origin", "https://web.test");
        preflight.Headers.Add("Access-Control-Request-Method", "GET");
        preflight.Headers.Add("Access-Control-Request-Headers", "authorization");
        var answer = await client.SendAsync(preflight);

        Assert.Equal(204, (int)answer.StatusCode);
        Assert.Equal("https://web.test", answer.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Empty(intake.To("/api/authorize"));

        using var real = new HttpRequestMessage(HttpMethod.Get, "/secret");
        real.Headers.Add("Origin", "https://web.test");
        Assert.Equal(403, (int)(await client.SendAsync(real)).StatusCode);
    }

    private static HttpRequestMessage Preflight(string path, string method)
    {
        var preflight = new HttpRequestMessage(HttpMethod.Options, path);
        preflight.Headers.Add("Origin", "https://web.test");
        preflight.Headers.Add("Access-Control-Request-Method", method);
        return preflight;
    }

    private static async Task AssertPreflightNeverRunsTheHandler(
        Action<WebApplicationBuilder>? build,
        Func<WebApplication, Func<IResult>, IEndpointConventionBuilder> map,
        bool useCors = true,
        string method = "GET")
    {
        var intake = new StubServer { Responder = Refuse };
        await using var app = Build(intake, build);
        app.UseRouting();
        app.UseEndPointBlank();
        if (useCors)
        {
            app.UseCors();
        }

        var ran = 0;
        map(app, () =>
        {
            Interlocked.Increment(ref ran);
            return Results.Text("SECRET-DATA");
        }).WithMetadata(new EndPointBlankAuthorizedAttribute());
        await app.StartAsync();

        using var preflight = Preflight("/secret", method);
        var answer = await app.GetTestClient().SendAsync(preflight);

        Assert.Equal(0, ran);
        Assert.DoesNotContain("SECRET-DATA", await answer.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(403, (int)answer.StatusCode);
    }

    [Fact]
    public Task A_preflight_to_an_endpoint_whose_cors_policy_is_missing_never_runs_the_handler() =>
        AssertPreflightNeverRunsTheHandler(
            b => b.Services.AddCors(),
            (app, handler) => app.MapGet("/secret", handler).RequireCors("no-such-policy"));

    [Fact]
    public Task A_preflight_to_an_unnamed_enable_cors_endpoint_with_no_default_policy_never_runs_the_handler() =>
        AssertPreflightNeverRunsTheHandler(
            b => b.Services.AddCors(o => o.AddPolicy("other", p => p.AllowAnyOrigin())),
            (app, handler) => app.MapGet("/secret", handler).WithMetadata(new Microsoft.AspNetCore.Cors.EnableCorsAttribute()));

    [Fact]
    public Task A_post_endpoint_with_a_missing_policy_never_runs_on_a_preflight() =>
        AssertPreflightNeverRunsTheHandler(
            b => b.Services.AddCors(),
            (app, handler) => app.MapPost("/secret", handler).RequireCors("typo"),
            method: "POST");

    [Fact]
    public Task A_preflight_without_use_cors_and_the_security_metadata_check_suppressed_never_runs_the_handler() =>
        AssertPreflightNeverRunsTheHandler(
            b =>
            {
                b.Services.AddCors(o => o.AddPolicy("web", p => p.WithOrigins("https://web.test").AllowAnyMethod()));
                b.Services.Configure<Microsoft.AspNetCore.Routing.RouteOptions>(o => o.SuppressCheckForUnhandledSecurityMetadata = true);
            },
            (app, handler) => app.MapGet("/secret", handler).RequireCors("web"),
            useCors: false);

    [Fact]
    public async Task A_preflight_answered_by_use_cors_is_reported_with_the_cors_status()
    {
        var intake = new StubServer { Responder = Refuse };
        await using var app = Build(intake, b => b.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins("https://web.test").AllowAnyMethod())));
        app.UseRouting();
        app.UseEndPointBlank();
        app.UseCors();
        var ran = 0;
        app.MapDelete("/secret", () => Interlocked.Increment(ref ran)).WithMetadata(new EndPointBlankAuthorizedAttribute(), new Microsoft.AspNetCore.Cors.EnableCorsAttribute());
        await app.StartAsync();

        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/secret");
        preflight.Headers.Add("Origin", "https://web.test");
        preflight.Headers.Add("Access-Control-Request-Method", "DELETE");
        var answer = await app.GetTestClient().SendAsync(preflight);

        Assert.Equal(204, (int)answer.StatusCode);
        Assert.Equal(0, ran);
        Assert.Empty(intake.To("/api/authorize"));
    }

    [Fact]
    public void A_plain_options_request_is_not_a_preflight()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "OPTIONS";
        context.Request.Headers.Origin = "https://web.test";
        var endpoint = new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new Microsoft.AspNetCore.Cors.EnableCorsAttribute("web")), "x");

        Assert.False(ReportInteractionMiddleware.IsCorsPreflight(context, endpoint));
        context.Request.Headers.AccessControlRequestMethod = "GET";
        Assert.True(ReportInteractionMiddleware.IsCorsPreflight(context, endpoint));
        Assert.False(ReportInteractionMiddleware.IsCorsPreflight(context, new Endpoint(_ => Task.CompletedTask, EndpointMetadataCollection.Empty, "y")));
    }
}
