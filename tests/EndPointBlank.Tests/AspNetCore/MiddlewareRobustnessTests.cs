using System.Text;
using System.Text.Json.Nodes;
using EndPointBlank.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace EndPointBlank.Tests.AspNetCore;

/// <summary>Request reporting must never fail, slow or misreport the request it observes.</summary>
public class MiddlewareRobustnessTests
{
    private static List<JsonObject> Rows(StubServer intake, string path) =>
        intake.To(path).SelectMany(c => c.Json["payload"]!.AsArray()).Select(n => n!.AsObject()).ToList();

    [Theory]
    [InlineData(3_000_000_000L)]
    [InlineData(long.MaxValue)]
    [InlineData(4_294_967_295L)]
    public async Task A_content_length_beyond_int_range_does_not_throw_while_reading_the_body(long declared)
    {
        var context = new DefaultHttpContext();
        context.Request.ContentLength = declared;
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"a\":1}"));

        var body = await HttpContextRequests.ReadBodyAsync(context, 1024, CancellationToken.None);

        Assert.Equal("{\"a\":1}", body);
        Assert.Equal(0, context.Request.Body.Position);
    }

    [Fact]
    public async Task A_huge_declared_content_length_is_still_tracked_and_served()
    {
        var intake = new StubServer();
        await using var app = await TestApp.StartAsync(
            TestApp.Filter,
            intake,
            map: a => a.MapPost("/sink", () => "ok"));

        var context = await app.GetTestServer().SendAsync(c =>
        {
            c.Request.Method = "POST";
            c.Request.Path = "/sink";
            c.Request.ContentLength = 3_000_000_000L;
            c.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"a\":1}"));
        });

        Assert.Equal(200, context.Response.StatusCode);
        await TestApp.WaitForAsync(() => intake.To("/api/application_responses").Count == 1, "the response row");
        Assert.Single(Rows(intake, "/api/application_requests"));
        Assert.Empty(intake.To("/api/application_errors"));
    }
}
