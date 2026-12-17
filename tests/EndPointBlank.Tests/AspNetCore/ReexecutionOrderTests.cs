using EndPointBlank.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EndPointBlank.Tests.AspNetCore;

/// <summary>
/// A re-execution target protected only by <see cref="EndPointBlankAuthorizedAttribute"/>/<see cref="EndPointBlankAuthenticatedAttribute"/>
/// metadata is checked whether the re-executing middleware runs before or after <c>UseEndPointBlank()</c> (QA S2):
/// placed after it, the re-execution never passes through the middleware.
/// </summary>
public class ReexecutionOrderTests
{
    public static readonly TheoryData<bool, bool, bool> Orders = new()
    {
        // (re-executor after UseEndPointBlank, status pages rather than exception handler, authenticate rather than authorize)
        { false, false, false },
        { true, false, false },
        { false, true, false },
        { true, true, false },
        { true, false, true },
        { true, true, true },
    };

    private static async Task<(WebApplication App, Func<int> Ran)> StartAsync(StubServer intake, bool after, bool statusPages, bool authenticate)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(TestRuntime.Create(intake));
        builder.Services.AddEndPointBlank(configureAspNetCore: o => o.RegisterEndpointsOnStartup = false);
        var app = builder.Build();

        void ReExecutor()
        {
            if (statusPages)
            {
                app.UseStatusCodePagesWithReExecute("/error");
            }
            else
            {
                app.UseExceptionHandler("/error");
            }
        }

        if (!after)
        {
            ReExecutor();
        }

        app.UseEndPointBlank();
        if (after)
        {
            ReExecutor();
        }

        var ran = 0;
        app.MapGet("/boom", string () => throw new InvalidOperationException("boom"));
        app.MapGet("/missing", () => Results.StatusCode(404));
        app.MapGet("/error", () =>
        {
            Interlocked.Increment(ref ran);
            return Results.Text("PROTECTED ERROR PAGE", statusCode: 500);
        }).WithMetadata(authenticate ? new EndPointBlankAuthenticatedAttribute() : new EndPointBlankAuthorizedAttribute());
        await app.StartAsync();
        return (app, () => Volatile.Read(ref ran));
    }

    [Theory]
    [MemberData(nameof(Orders))]
    public async Task A_metadata_protected_re_execution_target_is_checked_in_either_order(bool after, bool statusPages, bool authenticate)
    {
        var intake = new StubServer
        {
            Responder = r => r.Path is "/api/authorize" or "/api/authenticate"
                ? StubServer.Respond(401, "{\"error\":\"no\"}")
                : StubServer.Respond(201, "{}"),
        };
        var (app, ran) = await StartAsync(intake, after, statusPages, authenticate);
        await using var _ = app;

        var response = await app.GetTestClient().GetAsync(statusPages ? "/missing" : "/boom");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(0, ran());
        Assert.DoesNotContain("PROTECTED", body, StringComparison.Ordinal);
        Assert.Equal(401, (int)response.StatusCode);
        Assert.Single(intake.Requests, r => r.Path is "/api/authorize" or "/api/authenticate");
    }

    [Fact]
    public async Task A_grant_for_the_failing_endpoint_does_not_cover_a_re_execution_target_after_the_middleware()
    {
        var intake = new StubServer
        {
            Responder = r => r.Path == "/api/authorize"
                ? (r.Json["path"]!.GetValue<string>() == "/boom"
                    ? StubServer.Json(201, IntakeAuthorize.Granted())
                    : StubServer.Respond(403, "{\"error\":\"denied\"}"))
                : StubServer.Respond(201, "{}"),
        };
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(TestRuntime.Create(intake));
        builder.Services.AddEndPointBlank(configureAspNetCore: o => o.RegisterEndpointsOnStartup = false);
        await using var app = builder.Build();
        app.UseEndPointBlank();
        app.UseExceptionHandler("/error");
        var ran = 0;
        app.MapGet("/boom", string () => throw new InvalidOperationException("boom")).WithMetadata(new EndPointBlankAuthorizedAttribute());
        app.MapGet("/error", () =>
        {
            Interlocked.Increment(ref ran);
            return "SECRET";
        }).WithMetadata(new EndPointBlankAuthorizedAttribute());
        await app.StartAsync();

        var response = await app.GetTestClient().GetAsync("/boom");

        Assert.Equal(0, ran);
        Assert.Equal(403, (int)response.StatusCode);
        Assert.Equal(2, intake.To("/api/authorize").Count);
    }
}
