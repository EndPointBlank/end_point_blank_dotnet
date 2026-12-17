using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;

namespace EndPointBlank.Tests.AspNetCore;

/// <summary>
/// The behaviours every integration must have, asserted against all of them from one list.
/// </summary>
public class IntegrationContractTests
{
    private const string ExpectedDeprecation = "@1767225600";
    private const string ExpectedSunset = "Wed, 11 Nov 2026 11:11:11 GMT";

    public static TheoryData<string> Integrations => new(TestApp.Integrations);

    private static JsonObject Deprecation(string? sunset = "2026-11-11T11:11:11Z") =>
        new() { ["deprecated_at"] = "2026-01-01T00:00:00Z", ["sunset_at"] = sunset };

    private static StubServer Intake(Func<Recorded, HttpResponseMessage>? authorize = null) => new()
    {
        Responder = r => r.Path == "/api/authorize"
            ? (authorize ?? (_ => StubServer.Json(201, IntakeAuthorize.Granted())))(r)
            : StubServer.Respond(201, "{}"),
    };

    private static HttpRequestMessage Get(string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("Authorization", "Basic Y2xpZW50");
        return request;
    }

    private static async Task<(HttpResponseMessage Response, JsonObject Row)> CallAsync(StubServer intake, string integration, string path, Action<EndPointBlankOptions>? configure = null)
    {
        await using var app = await TestApp.StartAsync(integration, intake, configure);
        using var client = app.GetTestClient();
        var response = await client.SendAsync(Get(path));
        var row = await ResponseRowAsync(intake, 1);
        return (response, row);
    }

    private static async Task<JsonObject> ResponseRowAsync(StubServer intake, int count)
    {
        await TestApp.WaitForAsync(() => intake.To("/api/application_responses").Count >= count, "the response row");
        return Rows(intake, "/api/application_responses")[count - 1];
    }

    private static List<JsonObject> Rows(StubServer intake, string path) =>
        intake.To(path).SelectMany(c => c.Json["payload"]!.AsArray()).Select(n => n!.AsObject()).ToList();

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var v) ? string.Join(",", v)
        : response.Content.Headers.TryGetValues(name, out var c) ? string.Join(",", c) : null;

    [Theory]
    [MemberData(nameof(Integrations))]
    public async Task Emits_both_headers_when_the_version_is_deprecated(string integration)
    {
        var intake = Intake(_ => StubServer.Json(201, IntakeAuthorize.Granted(deprecation: Deprecation())));
        var (response, _) = await CallAsync(intake, integration, "/students/5");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ExpectedDeprecation, Header(response, "Deprecation"));
        Assert.Equal(ExpectedSunset, Header(response, "Sunset"));
    }

    [Theory]
    [MemberData(nameof(Integrations))]
    public async Task Emits_deprecation_alone_when_no_sunset_is_set(string integration)
    {
        var intake = Intake(_ => StubServer.Json(201, IntakeAuthorize.Granted(deprecation: Deprecation(null))));
        var (response, _) = await CallAsync(intake, integration, "/students/5");
        Assert.Equal(ExpectedDeprecation, Header(response, "Deprecation"));
        Assert.Null(Header(response, "Sunset"));
    }

    [Theory]
    [MemberData(nameof(Integrations))]
    public async Task Emits_nothing_when_the_version_is_not_deprecated(string integration)
    {
        var (response, _) = await CallAsync(Intake(), integration, "/students/5");
        Assert.Null(Header(response, "Deprecation"));
        Assert.Null(Header(response, "Sunset"));
    }

    [Theory]
    [MemberData(nameof(Integrations))]
    public async Task Never_overwrites_a_header_the_application_set(string integration)
    {
        var intake = Intake(_ => StubServer.Json(201, IntakeAuthorize.Granted(deprecation: Deprecation())));
        var (response, _) = await CallAsync(intake, integration, "/students/5?own=1");
        Assert.Equal("Mon, 01 Jan 2035 00:00:00 GMT", Header(response, "Sunset"));
        Assert.Equal(ExpectedDeprecation, Header(response, "Deprecation"));
    }

    [Theory]
    [MemberData(nameof(Integrations))]
    public async Task Records_the_headers_it_added(string integration)
    {
        var intake = Intake(_ => StubServer.Json(201, IntakeAuthorize.Granted(deprecation: Deprecation())));
        var (_, row) = await CallAsync(intake, integration, "/students/5");
        Assert.Equal(ExpectedDeprecation, row["headers"]!["Deprecation"]!.GetValue<string>());
        Assert.Equal(ExpectedSunset, row["headers"]!["Sunset"]!.GetValue<string>());
    }

    [Theory]
    [MemberData(nameof(Integrations))]
    public async Task A_malformed_timestamp_does_not_break_the_response(string integration)
    {
        var intake = Intake(_ => StubServer.Json(201, IntakeAuthorize.Granted(deprecation: new JsonObject { ["deprecated_at"] = "garbage" })));
        var (response, _) = await CallAsync(intake, integration, "/students/5");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(Header(response, "Deprecation"));
    }

    [Theory]
    [MemberData(nameof(Integrations))]
    public async Task The_application_response_reaches_the_caller_intact(string integration)
    {
        var (response, row) = await CallAsync(Intake(), integration, "/students/5");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(5, JsonNode.Parse(await response.Content.ReadAsStringAsync())!["id"]!.GetValue<int>());
        Assert.Equal(200, row["status"]!.GetValue<int>());
        Assert.Equal("/students/{id}", row["route"]!.GetValue<string>());
        Assert.Equal("GET", row["method"]!.GetValue<string>());
    }

    [Theory]
    [MemberData(nameof(Integrations))]
    public async Task Sends_the_route_pattern_not_the_concrete_path_to_authorize(string integration)
    {
        var intake = Intake();
        await CallAsync(intake, integration, "/students/5");
        var body = Assert.Single(intake.To("/api/authorize")).Json;
        Assert.Equal("/students/{id}", body["path"]!.GetValue<string>());
        Assert.Equal("GET", body["http_method"]!.GetValue<string>());
        Assert.Equal("Basic Y2xpZW50", body["client_auth"]!.GetValue<string>());
    }

    [Theory]
    [MemberData(nameof(Integrations))]
    public async Task Writes_the_request_row(string integration)
    {
        var intake = Intake();
        await CallAsync(intake, integration, "/students/5");
        var row = Assert.Single(Rows(intake, "/api/application_requests"));
        Assert.Equal("/students/5", row["path"]!.GetValue<string>());
        Assert.False(row["headers"]!.AsObject().ContainsKey("Authorization"));
    }

    [Theory]
    [InlineData(TestApp.Filter, 403)]
    [InlineData(TestApp.Metadata, 403)]
    [InlineData(TestApp.Mvc, 403)]
    [InlineData(TestApp.Filter, 401)]
    [InlineData(TestApp.Metadata, 401)]
    [InlineData(TestApp.Mvc, 401)]
    public async Task The_refusing_status_reaches_the_caller_and_the_response_row(string integration, int status)
    {
        var intake = Intake(_ => StubServer.Respond(status, "{\"error\":\"no grant\"}"));
        var (response, row) = await CallAsync(intake, integration, "/students/5");
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("Authorization failed: no grant", JsonNode.Parse(await response.Content.ReadAsStringAsync())!["error"]!.GetValue<string>());
        Assert.Equal(status, row["status"]!.GetValue<int>());
        Assert.Empty(intake.To("/api/application_errors"));
    }

    [Theory]
    [MemberData(nameof(Integrations))]
    public async Task An_unreachable_check_is_recorded_as_503(string integration)
    {
        var intake = Intake(_ => throw new HttpRequestException("down"));
        var (response, row) = await CallAsync(intake, integration, "/students/5");
        Assert.Equal(503, (int)response.StatusCode);
        Assert.Equal(503, row["status"]!.GetValue<int>());
    }

    [Theory]
    [MemberData(nameof(Integrations))]
    public async Task The_response_log_and_error_rows_name_the_caller(string integration)
    {
        var intake = Intake();
        await using var app = await TestApp.StartAsync(integration, intake);
        using var client = app.GetTestClient();

        await client.SendAsync(Get("/log/1"));
        var response = await client.SendAsync(Get("/boom/1"));
        Assert.Equal(500, (int)response.StatusCode);
        await ResponseRowAsync(intake, 2);

        foreach (var row in Rows(intake, "/api/application_responses").Concat(Rows(intake, "/api/application_logs")).Concat(Rows(intake, "/api/application_errors")))
        {
            Assert.Equal(IntakeAuthorize.SourceEnvironmentId, row["source_application_environment_id"]?.GetValue<string>());
        }

        var error = Assert.Single(Rows(intake, "/api/application_errors"));
        Assert.Equal("boom 1", error["message"]!.GetValue<string>());
        Assert.Equal("/boom/1", error["stamped_path"]!.GetValue<string>());
        Assert.Equal(500, Rows(intake, "/api/application_responses")[1]["status"]!.GetValue<int>());
        Assert.Equal("/log/1", Assert.Single(Rows(intake, "/api/application_logs"))["stamped_path"]!.GetValue<string>());
    }

    [Theory]
    [MemberData(nameof(Integrations))]
    public async Task A_request_authorized_from_the_cache_names_the_caller_too(string integration)
    {
        var intake = Intake();
        await using var app = await TestApp.StartAsync(integration, intake);
        using var client = app.GetTestClient();
        await client.SendAsync(Get("/students/1"));
        await client.SendAsync(Get("/students/2"));
        var second = await ResponseRowAsync(intake, 2);
        Assert.Single(intake.To("/api/authorize"));
        Assert.Equal(IntakeAuthorize.SourceEnvironmentId, second["source_application_environment_id"]!.GetValue<string>());
    }

    [Theory]
    [MemberData(nameof(Integrations))]
    public async Task The_view_can_read_the_calling_organization(string integration)
    {
        await using var app = await TestApp.StartAsync(integration, Intake());
        using var client = app.GetTestClient();
        var response = await client.SendAsync(Get("/org"));
        Assert.Equal(IntakeAuthorize.SourceOrganizationId, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [MemberData(nameof(Integrations))]
    public async Task The_caller_does_not_outlive_the_request(string integration)
    {
        var intake = Intake();
        await using var app = await TestApp.StartAsync(integration, intake);
        using var client = app.GetTestClient();
        await client.SendAsync(Get("/students/1"));
        await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/open"));
        var open = await ResponseRowAsync(intake, 2);
        Assert.Null(open["source_application_environment_id"]);
        Assert.Null(Assert.Single(Rows(intake, "/api/application_logs"))["source_application_environment_id"]);
        Assert.Null(RequestStore.Current);
    }
}
