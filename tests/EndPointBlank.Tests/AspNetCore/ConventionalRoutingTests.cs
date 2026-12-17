using System.Text.Json.Nodes;
using EndPointBlank.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace EndPointBlank.Tests.AspNetCore;

/// <summary>Conventionally routed MVC actions are authorized and registered one by one, not as one shared template.</summary>
public class ConventionalRoutingTests
{
    private static async Task<WebApplication> StartAsync(StubServer intake)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(TestRuntime.Create(intake));
        builder.Services.AddEndPointBlank(configureAspNetCore: o => o.RegisterEndpointsOnStartup = false);
        builder.Services.AddControllers().AddApplicationPart(typeof(ConventionalHomeController).Assembly);
        var app = builder.Build();
        app.UseEndPointBlank();
        app.MapControllerRoute("default", "{controller=ConventionalHome}/{action=Index}/{id?}");
        await app.StartAsync();
        return app;
    }

    [Fact]
    public async Task Each_conventional_action_is_authorized_with_its_own_path()
    {
        var intake = new StubServer { Responder = r => r.Path == "/api/authorize" ? StubServer.Json(201, IntakeAuthorize.Granted()) : StubServer.Respond(201, "{}") };
        await using var app = await StartAsync(intake);
        using var client = app.GetTestClient();

        Assert.Equal("index 5", await client.GetStringAsync("/ConventionalHome/Index/5"));
        Assert.Equal("report 7", await client.GetStringAsync("/ConventionalReports/Show/7"));

        var paths = intake.To("/api/authorize").Select(c => c.Json["path"]!.GetValue<string>()).ToList();
        Assert.Equal(new[] { "/ConventionalHome/Index/{id}", "/ConventionalReports/Show/{id}" }, paths);
    }

    [Fact]
    public async Task Each_conventional_action_is_registered_with_its_own_path()
    {
        var intake = new StubServer();
        await using var app = await StartAsync(intake);

        var endpoints = app.Services.GetRequiredService<EndpointDataSource>().Endpoints;
        var paths = EndpointRegistrar.Collect(endpoints).Select(e => e.Path).ToList();

        Assert.Contains("/ConventionalHome/Index/{id}", paths);
        Assert.Contains("/ConventionalReports/Show/{id}", paths);
        Assert.DoesNotContain("/{controller}/{action}/{id}", paths);
    }

    [Fact]
    public void Attribute_and_minimal_api_templates_are_rendered_unchanged()
    {
        var endpoint = new RouteEndpoint(
            _ => Task.CompletedTask,
            Microsoft.AspNetCore.Routing.Patterns.RoutePatternFactory.Parse(
                "/students/{id:int}",
                defaults: new { controller = "Students", action = "Show" },
                parameterPolicies: null,
                requiredValues: new { controller = "Students", action = "Show" }),
            0,
            EndpointMetadataCollection.Empty,
            "students");

        Assert.Equal("/students/{id}", RouteEndpointPatterns.Pattern(endpoint));
    }
}

[EndPointBlankAuthorized]
public sealed class ConventionalHomeController : Controller
{
    public IActionResult Index(int id) => Content("index " + id);
}

[EndPointBlankAuthorized]
public sealed class ConventionalReportsController : Controller
{
    public IActionResult Show(int id) => Content("report " + id);
}
