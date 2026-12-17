using System.Text.Json.Nodes;
using EndPointBlank.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EndPointBlank.Tests.AspNetCore;

/// <summary>A pipeline re-executed by <c>UseExceptionHandler("/path")</c> is the same request, reported once (QA F4).</summary>
public class ExceptionHandlerReexecutionTests
{
    private static List<JsonObject> Rows(StubServer intake, string path) =>
        intake.To(path).SelectMany(c => c.Json["payload"]!.AsArray()).Select(n => n!.AsObject()).ToList();

    private static async Task<WebApplication> StartAsync(StubServer intake, Action<WebApplication> map)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(TestRuntime.Create(intake));
        builder.Services.AddEndPointBlank(configureAspNetCore: o => o.RegisterEndpointsOnStartup = false);
        var app = builder.Build();
        app.UseExceptionHandler("/error");
        app.UseEndPointBlank();
        map(app);
        await app.StartAsync();
        return app;
    }

    [Fact]
    public async Task An_exception_rendered_by_a_re_executed_error_path_is_one_request_and_one_error()
    {
        var intake = new StubServer();
        await using var app = await StartAsync(intake, a =>
        {
            a.MapGet("/boom", string () => throw new InvalidOperationException("boom"));
            a.MapGet("/error", async (EndPointBlankRuntime runtime) =>
            {
                await runtime.Logs.InfoAsync("rendering the error page");
                return Results.Text("sorry", statusCode: 500);
            });
        });

        var response = await app.GetTestClient().GetAsync("/boom");

        Assert.Equal(500, (int)response.StatusCode);
        Assert.Equal("sorry", await response.Content.ReadAsStringAsync());
        var request = Assert.Single(Rows(intake, "/api/application_requests"));
        Assert.Equal("/boom", request["path"]!.GetValue<string>());
        var row = Assert.Single(Rows(intake, "/api/application_responses"));
        Assert.Equal(500, row["status"]!.GetValue<int>());
        var error = Assert.Single(Rows(intake, "/api/application_errors"));
        var log = Assert.Single(Rows(intake, "/api/application_logs"));
        var uuid = request["uuid"]!.GetValue<string>();
        Assert.Equal(uuid, row["uuid"]!.GetValue<string>());
        Assert.Equal(uuid, error["uuid"]!.GetValue<string>());
        Assert.Equal(uuid, log["uuid"]!.GetValue<string>());
        Assert.Equal("/boom", log["stamped_path"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_protected_error_path_is_still_checked_when_re_executed()
    {
        var intake = new StubServer
        {
            Responder = r => r.Path == "/api/authorize" ? StubServer.Respond(403, "{\"error\":\"denied\"}") : StubServer.Respond(201, "{}"),
        };
        var ran = 0;
        await using var app = await StartAsync(intake, a =>
        {
            a.MapGet("/boom", string () => throw new InvalidOperationException("boom"));
            a.MapGet("/error", () =>
            {
                Interlocked.Increment(ref ran);
                return "SECRET";
            }).WithMetadata(new EndPointBlankAuthorizedAttribute());
        });

        var response = await app.GetTestClient().GetAsync("/boom");

        Assert.Equal(0, ran);
        Assert.DoesNotContain("SECRET", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Single(intake.To("/api/authorize"));
    }
}
