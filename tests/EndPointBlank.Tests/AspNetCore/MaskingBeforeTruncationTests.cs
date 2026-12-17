using System.Text;
using System.Text.Json.Nodes;
using EndPointBlank.AspNetCore;
using EndPointBlank.Masking;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace EndPointBlank.Tests.AspNetCore;

/// <summary>Masking must see the whole body: no body is ever pruned or cut before a masking rule runs.</summary>
public class MaskingBeforeTruncationTests
{
    private const string Ssn = "123-45-6789";

    private static readonly MaskingRule[] SsnRule = { new() { Target = MaskingTargets.RequestBody, Path = "$..ssn" } };

    private static List<JsonObject> Rows(StubServer intake, string path) =>
        intake.To(path).SelectMany(c => c.Json["payload"]!.AsArray()).Select(n => n!.AsObject()).ToList();

    /// <summary>
    /// About 120 KB of JSON that is still far over the 10 000-byte ReportedBodyLimit after the default pruning
    /// (20 records of 20 fields of 200 bytes), with an SSN in every record.
    /// </summary>
    private static string LargeJson()
    {
        var people = new JsonArray();
        for (var i = 0; i < 20; i++)
        {
            var person = new JsonObject { ["ssn"] = Ssn };
            for (var f = 0; f < 19; f++)
            {
                person["field" + f] = new string('n', 300);
            }

            people.Add(person);
        }

        return new JsonObject { ["people"] = people }.ToJsonString();
    }

    private static async Task<JsonObject> PostAsync(string body, string? contentType, Action<EndPointBlankAspNetCoreOptions>? configure = null)
    {
        var intake = new StubServer();
        await using var app = await TestApp.StartAsync(
            TestApp.Filter,
            intake,
            o => o.MaskingRules = SsnRule,
            build: b => b.Services.Configure<EndPointBlankAspNetCoreOptions>(o => configure?.Invoke(o)),
            map: a => a.MapPost("/people", async (HttpContext c) => (await new StreamReader(c.Request.Body).ReadToEndAsync()).Length));
        using var client = app.GetTestClient();
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        if (contentType is not null)
        {
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        }

        var response = await client.PostAsync("/people", content);
        Assert.Equal(Encoding.UTF8.GetByteCount(body).ToString(System.Globalization.CultureInfo.InvariantCulture), await response.Content.ReadAsStringAsync());
        await TestApp.WaitForAsync(() => intake.To("/api/application_responses").Count == 1, "the response row");
        return Assert.Single(Rows(intake, "/api/application_requests"));
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("text/plain")]
    [InlineData(null)]
    public async Task A_path_rule_masks_a_large_json_body_whatever_its_content_type(string? contentType)
    {
        var row = await PostAsync(LargeJson(), contentType);

        var reported = row["request"]!.GetValue<string>();
        Assert.DoesNotContain(Ssn, reported, StringComparison.Ordinal);
        Assert.True(Encoding.UTF8.GetByteCount(reported) <= 10_000, $"{Encoding.UTF8.GetByteCount(reported)} bytes");
    }

    [Fact]
    public async Task A_large_json_body_is_pruned_to_valid_json_after_masking()
    {
        var row = await PostAsync(LargeJson(), "application/json");

        var reported = JsonNode.Parse(row["request"]!.GetValue<string>())!;
        Assert.Equal("...", reported["people"]![0]!["ssn"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_body_over_the_capture_limit_is_not_reported_rather_than_cut_mid_document()
    {
        var row = await PostAsync(LargeJson(), "application/json", o => o.MaxRequestBodyBytes = 1000);

        Assert.Null(row["request"]);
    }

    [Fact]
    public async Task A_body_exactly_at_the_capture_limit_is_reported()
    {
        var body = "{\"ssn\":\"" + Ssn + "\"}";
        var row = await PostAsync(body, "application/json", o => o.MaxRequestBodyBytes = Encoding.UTF8.GetByteCount(body));

        Assert.Equal("{\"ssn\":\"...\"}", row["request"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_runtime_prunes_only_after_masking_for_hosts_that_build_their_own_request()
    {
        var intake = new StubServer();
        var runtime = TestRuntime.Create(intake, o => o.MaskingRules = SsnRule);
        var request = new InboundRequest("POST", "/people", new Dictionary<string, string> { ["Content-Type"] = "application/json" })
        {
            Body = LargeJson(),
            ReportedBodyLimit = 2000,
        };

        using (RequestStore.Begin(request))
        {
            await runtime.Requests.WriteAsync();
        }

        var row = Assert.Single(Rows(intake, "/api/application_requests"));
        var reported = row["request"]!.GetValue<string>();
        Assert.DoesNotContain(Ssn, reported, StringComparison.Ordinal);
        Assert.True(Encoding.UTF8.GetByteCount(reported) <= 2000);
        JsonNode.Parse(reported);
    }

    [Fact]
    public async Task A_mask_hook_that_returns_the_body_as_json_is_still_pruned()
    {
        var intake = new StubServer();
        var runtime = TestRuntime.Create(intake, o =>
        {
            o.MaskingRules = SsnRule;
            o.MaskHook = (payload, type) =>
            {
                if (type == "request" && payload["request"] is JsonValue text && text.TryGetValue<string>(out var body))
                {
                    payload["request"] = JsonNode.Parse(body);
                }

                return payload;
            };
        });
        var request = new InboundRequest("POST", "/people", new Dictionary<string, string> { ["Content-Type"] = "application/json" })
        {
            Body = LargeJson(),
            ReportedBodyLimit = 2000,
        };

        using (RequestStore.Begin(request))
        {
            await runtime.Requests.WriteAsync();
        }

        var reported = Assert.Single(Rows(intake, "/api/application_requests"))["request"]!;
        Assert.Equal(System.Text.Json.JsonValueKind.Object, reported.GetValueKind());
        var json = reported.ToJsonString();
        Assert.DoesNotContain(Ssn, json, StringComparison.Ordinal);
        Assert.True(Encoding.UTF8.GetByteCount(json) <= 2000, $"{Encoding.UTF8.GetByteCount(json)} bytes");
    }

    [Fact]
    public async Task A_small_body_a_mask_hook_returns_as_json_is_kept_as_it_is()
    {
        var intake = new StubServer();
        var runtime = TestRuntime.Create(intake, o => o.MaskHook = (payload, _) =>
        {
            payload["request"] = new JsonObject { ["ok"] = true };
            return payload;
        });
        var request = new InboundRequest("POST", "/people", new Dictionary<string, string> { ["Content-Type"] = "application/json" })
        {
            Body = "{}",
            ReportedBodyLimit = 2000,
        };

        using (RequestStore.Begin(request))
        {
            await runtime.Requests.WriteAsync();
        }

        Assert.Equal("{\"ok\":true}", Assert.Single(Rows(intake, "/api/application_requests"))["request"]!.ToJsonString());
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(3, true)]
    [InlineData(0, false)]
    [InlineData(3, false)]
    public async Task A_reported_body_limit_too_small_for_any_json_still_writes_the_row(int limit, bool hookParses)
    {
        var intake = new StubServer();
        var runtime = TestRuntime.Create(intake, o => o.MaskHook = (payload, _) =>
        {
            if (hookParses)
            {
                payload["request"] = new JsonObject { ["name"] = "a long enough value" };
            }

            return payload;
        });
        var request = new InboundRequest("POST", "/people", new Dictionary<string, string> { ["Content-Type"] = "application/json" })
        {
            Body = "{\"name\":\"a long enough value\"}",
            ReportedBodyLimit = limit,
        };

        using (RequestStore.Begin(request))
        {
            await runtime.Requests.WriteAsync();
        }

        var row = Assert.Single(Rows(intake, "/api/application_requests"));
        var reported = row["request"];
        Assert.True(reported is null || Encoding.UTF8.GetByteCount(reported.ToJsonString()) <= Math.Max(limit, 4), reported?.ToJsonString());
    }
}
