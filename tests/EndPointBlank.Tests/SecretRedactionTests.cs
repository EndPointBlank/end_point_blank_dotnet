using System.Text.Json;
using System.Text.Json.Nodes;
using EndPointBlank.Tests.Management;
using EndPointBlank.Tokens;

namespace EndPointBlank.Tests;

/// <summary>Secrets never reach ToString() or JSON serialization (and so never structured logging).</summary>
public class SecretRedactionTests
{
    [Fact]
    public void A_token_result_does_not_print_or_serialize_its_token()
    {
        var result = new TokenResult(TokenOutcome.Success, 201, new JsonObject
        {
            ["token"] = "bearer-SECRET",
            ["base_url"] = "https://provider.test",
            ["expired_at"] = "2030-01-01T00:00:00Z",
        });

        Assert.Equal("bearer-SECRET", result.Token);
        Assert.DoesNotContain("bearer-SECRET", result.ToString(), StringComparison.Ordinal);
        Assert.Contains("Outcome = Success", result.ToString(), StringComparison.Ordinal);
        Assert.Contains("Status = 201", result.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("bearer-SECRET", JsonSerializer.Serialize(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Management_models_do_not_serialize_their_secrets()
    {
        var (client, server, _) = ManagementClientTests.Create();
        using var _ = client;

        server.Responder = _ => StubServer.Respond(200, "{\"data\":{\"id\":\"cr1\",\"client_secret\":\"supersecret\",\"secret_last_4\":\"cret\"}}");
        var credential = await client.Credentials.RotateAsync("cr1");
        server.Responder = _ => StubServer.Respond(201, "{\"data\":{\"id\":\"c1\",\"invite_code\":\"INV-SECRET\",\"contacts\":[{\"email\":\"a@b.test\",\"invite_code\":\"NESTED-SECRET\"}]}}");
        var invited = await client.Clients.CreateAsync("Globex");
        server.Responder = _ => StubServer.Respond(201, "{\"data\":{\"client_id\":\"c1\",\"url\":\"https://portal.test/managed/sessions/abc\"}}");
        var session = await client.Clients.CreatePortalSessionAsync("c1");

        Assert.Equal("supersecret", credential.ClientSecret);
        Assert.Equal("INV-SECRET", invited.InviteCode);
        Assert.Equal("https://portal.test/managed/sessions/abc", session.Url);

        var json = JsonSerializer.Serialize(credential) + JsonSerializer.Serialize(invited) + JsonSerializer.Serialize(session);
        Assert.DoesNotContain("supersecret", json, StringComparison.Ordinal);
        Assert.DoesNotContain("INV-SECRET", json, StringComparison.Ordinal);
        Assert.DoesNotContain("NESTED-SECRET", json, StringComparison.Ordinal);
        Assert.DoesNotContain("sessions/abc", json, StringComparison.Ordinal);
        Assert.Contains("cret", json, StringComparison.Ordinal);

        Assert.False(credential.Raw.ContainsKey("client_secret"));
        Assert.Equal("cr1", credential.Raw["id"]!.GetValue<string>());
        Assert.False(session.Raw.ContainsKey("url"));
        Assert.Equal("c1", session.Raw["client_id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Changing_raw_changes_nothing()
    {
        var (client, server, _) = ManagementClientTests.Create();
        using var _ = client;
        server.Responder = _ => StubServer.Respond(200, "{\"data\":{\"id\":\"cr1\",\"client_secret\":\"supersecret\"}}");
        var credential = await client.Credentials.RotateAsync("cr1");

        credential.Raw["client_secret"] = "replaced";

        Assert.False(credential.Raw.ContainsKey("client_secret"));
    }
}
