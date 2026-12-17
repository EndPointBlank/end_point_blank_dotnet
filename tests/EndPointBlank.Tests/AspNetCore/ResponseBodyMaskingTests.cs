using System.Text;
using System.Text.Json.Nodes;
using EndPointBlank.AspNetCore;
using EndPointBlank.Masking;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace EndPointBlank.Tests.AspNetCore;

/// <summary>Response bodies are masked whole and only then cut; bodies that cannot be masked are not reported.</summary>
public class ResponseBodyMaskingTests
{
    private const string Token = "tok_live_SECRET";

    private static readonly MaskingRule[] TokenRule = { new() { Target = MaskingTargets.ResponseBody, Path = "$..token" } };

    private static List<JsonObject> Rows(StubServer intake, string path) =>
        intake.To(path).SelectMany(c => c.Json["payload"]!.AsArray()).Select(n => n!.AsObject()).ToList();

    /// <summary>A JSON document of about 3 KB, longer than the 1024-character cut, whose secret comes first.</summary>
    private static string LargeJson() =>
        new JsonObject { ["token"] = Token, ["padding"] = new string('p', 3000) }.ToJsonString();

    private static async Task<JsonObject> GetAsync(Func<HttpContext, Task> respond, Action<EndPointBlankAspNetCoreOptions>? configure = null)
    {
        var intake = new StubServer();
        await using var app = await TestApp.StartAsync(
            TestApp.Filter,
            intake,
            o => o.MaskingRules = TokenRule,
            build: b => b.Services.Configure<EndPointBlankAspNetCoreOptions>(o =>
            {
                o.CaptureResponseBody = true;
                configure?.Invoke(o);
            }),
            map: a => a.MapGet("/thing", respond));
        using var client = app.GetTestClient();
        await client.GetAsync("/thing");
        await TestApp.WaitForAsync(() => intake.To("/api/application_responses").Count == 1, "the response row");
        return Assert.Single(Rows(intake, "/api/application_responses"));
    }

    [Fact]
    public async Task The_reporter_masks_the_whole_body_before_cutting_it()
    {
        var intake = new StubServer();
        var runtime = TestRuntime.Create(intake, o => o.MaskingRules = new[]
        {
            new MaskingRule { Target = MaskingTargets.ResponseBody, Path = "$.padding", ReplacementValue = "[hidden]" },
        });

        await runtime.Responses.WriteAsync(200, body: LargeJson());

        var row = Assert.Single(Rows(intake, "/api/application_responses"));
        var body = row["body"]!.GetValue<string>();
        Assert.Equal("{\"token\":\"" + Token + "\",\"padding\":\"[hidden]\"}", body);
    }

    [Fact]
    public async Task A_json_response_over_1_kb_is_masked_by_path()
    {
        var row = await GetAsync(c => c.Response.WriteAsJsonAsync(JsonNode.Parse(LargeJson())));

        var body = row["body"]!.GetValue<string>();
        Assert.DoesNotContain(Token, body, StringComparison.Ordinal);
        Assert.True(body.Length <= 1024 + 3);
    }

    [Fact]
    public async Task A_response_over_the_capture_limit_is_not_reported_rather_than_cut_before_masking()
    {
        var row = await GetAsync(c => c.Response.WriteAsJsonAsync(JsonNode.Parse(LargeJson())), o => o.MaxResponseBodyBytes = 2000);

        Assert.Null(row["body"]);
    }

    [Fact]
    public async Task A_compressed_response_is_not_reported()
    {
        var row = await GetAsync(async c =>
        {
            c.Response.ContentType = "application/json";
            c.Response.Headers.ContentEncoding = "gzip";
            await c.Response.Body.WriteAsync(new byte[] { 0x1f, 0x8b, 0x08, 0x00, 0xff, 0xfe });
        });

        Assert.Null(row["body"]);
    }

    [Fact]
    public async Task A_binary_response_is_not_reported()
    {
        var row = await GetAsync(async c =>
        {
            c.Response.ContentType = "image/png";
            await c.Response.Body.WriteAsync(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0xff, 0xfe });
        });

        Assert.Null(row["body"]);
    }

    [Theory]
    [InlineData("text/plain; charset=utf-8", true)]
    [InlineData("application/json", true)]
    [InlineData("application/problem+json", true)]
    [InlineData("application/xml", true)]
    [InlineData("application/x-www-form-urlencoded", true)]
    [InlineData("image/png", false)]
    [InlineData("application/octet-stream", false)]
    [InlineData(null, true)]
    public void Only_text_content_types_are_reported(string? contentType, bool text) =>
        Assert.Equal(text, ReportInteractionMiddleware.IsText(contentType));

    [Fact]
    public async Task A_small_text_response_is_still_reported_whole()
    {
        var row = await GetAsync(c => c.Response.WriteAsync("hello", Encoding.UTF8));

        Assert.Equal("hello", row["body"]!.GetValue<string>());
    }
}
