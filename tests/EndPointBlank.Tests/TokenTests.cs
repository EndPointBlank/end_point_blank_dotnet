using EndPointBlank.Tokens;
using System.Text.Json.Nodes;
using EndPointBlank.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace EndPointBlank.Tests;

public class TokenTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static HttpResponseMessage Minted(string token = "tok-1", string baseUrl = "https://api.example.com", DateTimeOffset? expires = null) =>
        StubServer.Json(201, new JsonObject
        {
            ["token"] = token,
            ["base_url"] = baseUrl,
            ["expired_at"] = (expires ?? Now.AddHours(1)).ToString("o"),
        });

    private static (StubServer Intake, EndPointBlankRuntime Runtime, FakeTimeProvider Time) Create(Action<EndPointBlankOptions>? configure = null)
    {
        var intake = new StubServer { Responder = _ => Minted() };
        var time = new FakeTimeProvider(Now);
        return (intake, TestRuntime.Create(intake, configure, time), time);
    }

    [Fact]
    public async Task Mints_with_basic_auth_the_sdk_header_and_the_stripped_url()
    {
        var (intake, runtime, _) = Create(o => o.TokenTtl = 600);
        var header = await runtime.Authorization.HeaderAsync("https://user:pw@api.example.com/orders?x=1#f");

        Assert.Equal("Bearer tok-1", header);
        var call = Assert.Single(intake.Requests);
        Assert.Equal("https://intake.test/api/access_token", call.Uri.ToString());
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("Basic " + Convert.ToBase64String("client:secret"u8.ToArray()), call.Header("Authorization"));
        Assert.Equal("dotnet/" + EndPointBlankSdk.Version, call.Header("x-epb-sdk"));
        Assert.StartsWith("application/json", call.Header("Content-Type"));
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["base_url"] = "https://api.example.com/orders", ["token_ttl"] = 600 }, call.Json));
    }

    [Fact]
    public async Task Omits_token_ttl_when_unset()
    {
        var (intake, runtime, _) = Create();
        await runtime.AccessTokens.TokenAsync("https://api.example.com/");
        Assert.False(intake.Requests[0].Json.ContainsKey("token_ttl"));
    }

    [Fact]
    public async Task Reuses_a_token_for_any_url_under_its_base_url_by_longest_prefix()
    {
        var (intake, runtime, _) = Create();
        intake.Responder = r => r.Json["base_url"]!.GetValue<string>().StartsWith("https://api.example.com/v2", StringComparison.Ordinal)
            ? Minted("tok-v2", "https://api.example.com/v2")
            : Minted("tok-root", "https://api.example.com");

        Assert.Equal("tok-root", await runtime.AccessTokens.TokenAsync("https://api.example.com/orders"));
        Assert.Equal("tok-root", await runtime.AccessTokens.TokenAsync("https://api.example.com/v1/x"));
        Assert.Single(intake.Requests);

        Assert.Equal("tok-root", await runtime.AccessTokens.TokenAsync("https://api.example.com/v2/x"));
        Assert.Single(intake.Requests);
        Assert.Equal("tok-root", await runtime.AccessTokens.TokenAsync("https://api.example.comevil/x"));
        Assert.Equal(2, intake.Requests.Count);
    }

    [Fact]
    public async Task Refreshes_when_two_minutes_remain()
    {
        var (intake, runtime, time) = Create();
        await runtime.AccessTokens.TokenAsync("https://api.example.com/a");
        time.Advance(TimeSpan.FromMinutes(57));
        await runtime.AccessTokens.TokenAsync("https://api.example.com/a");
        Assert.Single(intake.Requests);
        time.Advance(TimeSpan.FromMinutes(1.5));
        await runtime.AccessTokens.TokenAsync("https://api.example.com/a");
        Assert.Equal(2, intake.Requests.Count);
    }

    [Theory]
    [InlineData(401, TokenOutcome.CredentialRejected)]
    [InlineData(403, TokenOutcome.RequestRejected)]
    [InlineData(422, TokenOutcome.RequestRejected)]
    [InlineData(500, TokenOutcome.ServerError)]
    [InlineData(503, TokenOutcome.ServerError)]
    public async Task Classifies_a_refused_mint(int status, TokenOutcome outcome)
    {
        var (intake, runtime, _) = Create();
        intake.Responder = _ => StubServer.Respond(status, "{\"error\":\"no\"}");
        var result = await runtime.AccessTokens.TokenResultAsync("https://api.example.com");
        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(status, result.Status);
        Assert.Null(result.Token);
        Assert.Equal(outcome, runtime.AccessTokens.LastFailure("https://api.example.com/x")!.Outcome);
    }

    [Fact]
    public async Task A_success_without_token_or_base_url_is_a_server_error()
    {
        var (intake, runtime, _) = Create();
        intake.Responder = _ => StubServer.Respond(201, "{\"token\":\"t\"}");
        Assert.Equal(TokenOutcome.ServerError, (await runtime.AccessTokens.TokenResultAsync("https://api.example.com")).Outcome);
    }

    [Fact]
    public async Task A_transport_failure_is_retried_three_times_then_reported()
    {
        var (intake, runtime, _) = Create();
        intake.Responder = _ => throw new HttpRequestException("refused");
        var result = await runtime.AccessTokens.TokenResultAsync("https://api.example.com");
        Assert.Equal(TokenOutcome.TransportError, result.Outcome);
        Assert.Null(result.Status);
        Assert.Equal(3, intake.Requests.Count);
    }

    [Fact]
    public async Task Header_raises_token_unavailable_with_a_message_that_names_the_cause()
    {
        var (intake, runtime, _) = Create();
        intake.Responder = _ => StubServer.Respond(401, "{}");
        var ex = await Assert.ThrowsAsync<TokenUnavailableException>(() => runtime.Authorization.HeaderAsync("https://u:p@api.example.com/x?q=secret"));
        Assert.Equal(
            "Could not mint an EndPointBlank access token for https://api.example.com/x: intake rejected this application's client " +
            "credential (HTTP 401); retrying cannot help -- re-issue the credential. " + TokenUnavailableException.CredentialsNeverSent,
            ex.Message);
        Assert.Equal(TokenOutcome.CredentialRejected, ex.Outcome);
        Assert.Equal(401, ex.Status);
        Assert.Null(ex.Failure!.Payload);
        Assert.DoesNotContain("q=secret", ex.Message);
        Assert.DoesNotContain("u:p@", ex.Message);
    }

    [Theory]
    [InlineData(TokenOutcome.RequestRejected, 403, "intake refused the token request (HTTP 403); check the URL and that a grant covers the target")]
    [InlineData(TokenOutcome.ServerError, 502, "intake failed to issue a token (HTTP 502); this may be transient")]
    [InlineData(TokenOutcome.TransportError, null, "intake could not be reached (timeout, connection refused or retries exhausted); this may be transient")]
    public void Token_unavailable_messages(TokenOutcome outcome, int? status, string reason)
    {
        var ex = new TokenUnavailableException("https://api.example.com", new TokenResult(outcome, status));
        Assert.Contains(": " + reason + ".", ex.Message);
        Assert.False(ex.Unexpected);
    }

    [Fact]
    public void Token_unavailable_for_an_unparseable_url_and_an_unexpected_failure()
    {
        var ex = new TokenUnavailableException("nonsense", unexpected: true, cause: new InvalidOperationException("boom"));
        Assert.Contains("the requested URL (not shown: it could not be parsed)", ex.Message);
        Assert.Contains("the token request failed unexpectedly", ex.Message);
        Assert.True(ex.Unexpected);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
    }

    [Fact]
    public async Task Header_refuses_a_missing_credential_without_calling_intake()
    {
        var (intake, runtime, _) = Create(o => o.ClientSecret = null);
        var ex = await Assert.ThrowsAsync<ConfigurationException>(() => runtime.Authorization.HeaderAsync("https://api.example.com"));
        Assert.Contains("client_secret", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(intake.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("api.example.com")]
    [InlineData("ftp://api.example.com")]
    public async Task Header_refuses_a_url_it_cannot_mint_for(string url)
    {
        var (intake, runtime, _) = Create();
        await Assert.ThrowsAsync<ArgumentException>(() => runtime.Authorization.HeaderAsync(url));
        Assert.Empty(intake.Requests);
    }

    [Fact]
    public async Task Invalidate_discards_only_that_token()
    {
        var (intake, runtime, _) = Create();
        await runtime.AccessTokens.TokenAsync("https://api.example.com");
        Assert.True(runtime.AccessTokens.Exists("https://api.example.com/x"));
        runtime.AccessTokens.Invalidate("other");
        Assert.True(runtime.AccessTokens.Exists("https://api.example.com/x"));
        runtime.AccessTokens.Invalidate("tok-1");
        Assert.False(runtime.AccessTokens.Exists("https://api.example.com/x"));
        await runtime.AccessTokens.TokenAsync("https://api.example.com");
        Assert.Equal(2, intake.Requests.Count);
    }

    [Fact]
    public async Task The_handler_attaches_the_token_and_drops_it_on_a_401()
    {
        var (intake, runtime, _) = Create();
        var provider = new StubServer { Responder = _ => StubServer.Respond(401) };
        using var client = new HttpClient(new EndPointBlankTokenHandler(runtime) { InnerHandler = provider });

        var response = await client.GetAsync("https://api.example.com/orders");
        Assert.Equal(401, (int)response.StatusCode);
        Assert.Equal("Bearer tok-1", provider.Requests[0].Header("Authorization"));
        Assert.False(runtime.AccessTokens.Exists("https://api.example.com/orders"));

        provider.Responder = _ => StubServer.Respond(200);
        await client.GetAsync("https://api.example.com/orders");
        Assert.Equal(2, intake.Requests.Count);
    }

    [Fact]
    public async Task The_handler_does_not_send_when_no_token_can_be_minted()
    {
        var (intake, runtime, _) = Create();
        intake.Responder = _ => StubServer.Respond(500);
        var provider = new StubServer();
        using var client = new HttpClient(new EndPointBlankTokenHandler(runtime) { InnerHandler = provider });
        await Assert.ThrowsAsync<TokenUnavailableException>(() => client.GetAsync("https://api.example.com/orders"));
        Assert.Empty(provider.Requests);
    }

}
