using EndPointBlank.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EndPointBlank.Tests.AspNetCore;

/// <summary>
/// One provider application, built three ways: a minimal API protected by the endpoint filter, a minimal API
/// protected by metadata the middleware enforces, and an MVC controller with the attribute. Every behaviour in
/// <see cref="IntegrationContractTests"/> runs against all three (the Python suite's test_integration_contract.py).
/// </summary>
public static class TestApp
{
    public const string Filter = "minimal-filter";
    public const string Metadata = "minimal-metadata";
    public const string Mvc = "mvc";

    public static readonly string[] Integrations = { Filter, Metadata, Mvc };

    public static async Task<WebApplication> StartAsync(
        string integration,
        StubServer intake,
        Action<EndPointBlankOptions>? configure = null,
        Action<WebApplicationBuilder>? build = null,
        Action<WebApplication>? map = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(TestRuntime.Create(intake, configure));
        builder.Services.AddEndPointBlank(configureAspNetCore: o => o.RegisterEndpointsOnStartup = false);
        builder.Services.AddProblemDetails();
        if (integration == Mvc)
        {
            builder.Services.AddControllers().AddApplicationPart(typeof(StudentsController).Assembly);
        }

        build?.Invoke(builder);
        var app = builder.Build();
        app.UseExceptionHandler();
        app.UseEndPointBlank();

        if (integration == Mvc)
        {
            app.MapControllers();
        }
        else
        {
            IEndpointConventionBuilder Protect(IEndpointConventionBuilder endpoint) =>
                integration == Filter ? endpoint.RequireEndPointBlankAuthorization() : endpoint.WithMetadata(new EndPointBlankAuthorizedAttribute());

            Protect(app.MapGet("/students/{id:int}", (int id, HttpContext context) =>
            {
                if (context.Request.Query["own"] == "1")
                {
                    context.Response.Headers["Sunset"] = "Mon, 01 Jan 2035 00:00:00 GMT";
                }

                return Results.Json(new { id });
            }));
            Protect(app.MapGet("/boom/{id:int}", string (int id) => throw new InvalidOperationException("boom " + id)));
            Protect(app.MapGet("/org", () => RequestStore.GetSourceOrganizationId() ?? "none"));
            Protect(app.MapGet("/log/{id:int}", async (int id, EndPointBlankRuntime runtime) =>
            {
                await runtime.Logs.InfoAsync("hello " + id);
                return "logged";
            }));
        }

        app.MapGet("/open", async (EndPointBlankRuntime runtime) =>
        {
            await runtime.Logs.InfoAsync("open");
            return "open";
        });

        map?.Invoke(app);
        await app.StartAsync();
        return app;
    }

    public static async Task WaitForAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Timed out waiting for " + what);
            }

            await Task.Delay(10);
        }
    }
}

[ApiController]
[EndPointBlankAuthorized]
public sealed class StudentsController : ControllerBase
{
    private readonly EndPointBlankRuntime _runtime;

    public StudentsController(EndPointBlankRuntime runtime)
    {
        _runtime = runtime;
    }

    [HttpGet("students/{id:int}")]
    public IActionResult Show(int id, [FromQuery] string? own)
    {
        if (own == "1")
        {
            Response.Headers["Sunset"] = "Mon, 01 Jan 2035 00:00:00 GMT";
        }

        return new JsonResult(new { id });
    }

    [HttpGet("boom/{id:int}")]
    public IActionResult Boom(int id) => throw new InvalidOperationException("boom " + id);

    [HttpGet("org")]
    public string Org() => RequestStore.GetSourceOrganizationId() ?? "none";

    [HttpGet("log/{id:int}")]
    public async Task<string> Log(int id)
    {
        await _runtime.Logs.InfoAsync("hello " + id);
        return "logged";
    }
}
