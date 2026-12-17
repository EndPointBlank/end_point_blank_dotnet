using Microsoft.Extensions.Logging;
using System.Text.Json.Nodes;
using EndPointBlank.Management;
using static EndPointBlank.Tests.Management.ManagementClientTests;

namespace EndPointBlank.Tests.Management;

public class ManagementConstructionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("epb_mk_")]
    [InlineData("abc")]
    [InlineData("Basic abc")]
    [InlineData("runtime-secret-never-sent")]
    [InlineData("epb_xx_123")]
    [InlineData("epb_mk_SECRETPART\nx")]
    [InlineData("epb_mk_SECRET\r\nInjected: 1")]
    [InlineData("epb_mk_SECRET PART")]
    [InlineData("epb_mk_SECRET\tPART")]
    [InlineData("epb_mk_SECRET+PART/=")]
    [InlineData("epb_mk_SECRÉT")]
    public void Refuses_anything_but_a_management_key(string? key)
    {
        var ex = Assert.Throws<ConfigurationException>(() => new ManagementClient(new ManagementClientOptions { Key = key }));
        Assert.Contains("epb_mk_", ex.Message);
        Assert.DoesNotContain("SECRET", ex.Message);
        if (!string.IsNullOrWhiteSpace(key) && key != "epb_mk_")
        {
            Assert.DoesNotContain(key, ex.Message);
        }
    }

    [Fact]
    public void Accepts_a_key_as_the_portal_mints_it()
    {
        using var client = new ManagementClient("epb_mk_" + string.Concat(Enumerable.Repeat("Ab9-_", 8)));
        Assert.Equal("https://app.endpointblank.com", client.BaseUrl);
        Assert.Equal(2, client.MaxRetries);
    }

    [Fact]
    public void Base_url_is_overridable_and_the_trailing_slash_dropped()
    {
        using var client = new ManagementClient(new ManagementClientOptions { Key = Key, BaseUrl = "https://portal.test/" });
        Assert.Equal("https://portal.test", client.BaseUrl);
    }

    [Theory]
    [InlineData("")]
    [InlineData("portal.test")]
    [InlineData("ftp://portal.test")]
    [InlineData("https://user:pw@portal.test")]
    [InlineData("https://portal.test?x=1")]
    [InlineData("https://portal.test#f")]
    public void Refuses_a_bad_base_url(string url) =>
        Assert.Throws<ArgumentException>(() => new ManagementClient(new ManagementClientOptions { Key = Key, BaseUrl = url }));

    [Fact]
    public void Refuses_negative_max_retries() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ManagementClient(new ManagementClientOptions { Key = Key, MaxRetries = -1 }));

    [Fact]
    public void To_string_redacts_the_key()
    {
        using var client = new ManagementClient(Key);
        Assert.DoesNotContain(Key, client.ToString());
        Assert.Contains("REDACTED", client.ToString());
    }

    [Fact]
    public async Task Surrounding_whitespace_in_the_key_is_dropped()
    {
        var server = new StubServer { Responder = _ => StubServer.Respond(200, "{\"data\":{\"id\":\"o1\"}}") };
        using var client = new ManagementClient(new ManagementClientOptions { Key = "  " + Key + "\n", BaseUrl = Base, HttpMessageHandler = server });
        await client.GetOrganizationAsync();
        Assert.Equal("Bearer " + Key, server.Requests[0].Header("Authorization"));
    }
}

public class ManagementRequestTests
{
    [Fact]
    public async Task Get_sends_bearer_key_accept_and_user_agent_and_no_runtime_headers()
    {
        var (client, server, _) = Create();
        server.Responder = _ => StubServer.Respond(200, "{\"data\":{\"id\":\"o1\"}}");
        await client.GetOrganizationAsync();
        var request = server.Requests[0];
        Assert.Equal("https://portal.test/api/v1/organization", request.Uri.ToString());
        Assert.Equal("Bearer " + Key, request.Header("Authorization"));
        Assert.Equal("application/json", request.Header("Accept"));
        Assert.Equal("end-point-blank-dotnet/" + EndPointBlankSdk.Version + " (management; dotnet)", request.Header("User-Agent"));
        Assert.Null(request.Header("x-epb-sdk"));
        Assert.DoesNotContain(request.Headers.Values, v => v.StartsWith("Basic", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ids_are_escaped_into_one_path_segment()
    {
        var (client, server, _) = Create();
        server.Responder = _ => StubServer.Respond(200, "{\"data\":{\"id\":\"x\"}}");
        await client.Clients.GetAsync("a/b c?d");
        Assert.Equal("/api/v1/clients/a%2Fb%20c%3Fd", server.Requests[0].Uri.AbsolutePath);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public async Task Refuses_an_empty_id(string? id)
    {
        var (client, server, _) = Create();
        await Assert.ThrowsAsync<ArgumentException>(() => client.Clients.GetAsync(id!));
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("...")]
    public async Task Refuses_a_dot_segment_id_without_a_request(string id)
    {
        var (client, server, _) = Create();
        await Assert.ThrowsAsync<ArgumentException>(() => client.Applications.DeleteAsync(id));
        await Assert.ThrowsAsync<ArgumentException>(() => client.Credentials.RotateAsync(id));
        Assert.Throws<ArgumentException>(() => client.ForManagedClient(id));
        Assert.Throws<ArgumentException>(() => client.Clients.ListAllGrantsAsync(id));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task Ids_with_dots_inside_are_fine()
    {
        var (client, server, _) = Create();
        server.Responder = _ => StubServer.Respond(200, "{\"data\":{\"id\":\"x\"}}");
        await client.Environments.GetAsync("a.b");
        Assert.Equal("/api/v1/environments/a.b", server.Requests[0].Uri.AbsolutePath);
    }

    [Fact]
    public async Task Models_read_their_fields_and_keep_secrets_out_of_to_string()
    {
        var (client, server, _) = Create();
        server.Responder = _ => StubServer.Respond(200,
            "{\"data\":{\"id\":\"cr1\",\"client_secret\":\"supersecret\",\"secret_last4\":\"cret\",\"previous_secret\":{\"last_4\":\"0ld1\",\"expires_at\":\"2026-01-01T00:00:00Z\"}}}");
        var credential = await client.Credentials.RotateAsync("cr1");
        Assert.Equal("supersecret", credential.ClientSecret);
        Assert.Equal("0ld1", credential.PreviousSecret!.Last4);
        Assert.DoesNotContain("supersecret", credential.ToString());

        server.Responder = _ => StubServer.Respond(201,
            "{\"data\":{\"id\":\"c1\",\"status\":\"pending\",\"invite_code\":\"INV-SECRET\",\"pre_assignments\":{\"packages\":[{\"id\":\"as1\"}],\"grants\":[{\"id\":\"g1\"}]}}}");
        var created = await client.Clients.CreateAsync("Globex");
        Assert.Equal("INV-SECRET", created.InviteCode);
        Assert.DoesNotContain("INV-SECRET", created.ToString());
        Assert.Equal("as1", created.PreAssignments!.Packages[0].Id);
        Assert.Equal("g1", created.PreAssignments!.Grants[0].Id);

        server.Responder = _ => StubServer.Respond(201, "{\"data\":{\"client_id\":\"c1\",\"url\":\"https://portal.test/managed/sessions/abc\"}}");
        var session = await client.Clients.CreatePortalSessionAsync("c1");
        Assert.Equal("https://portal.test/managed/sessions/abc", session.Url);
        Assert.DoesNotContain("sessions/abc", session.ToString());

        server.Responder = _ => StubServer.Respond(200, "{\"data\":{\"id\":\"g1\",\"deleted\":true,\"still_granted_by_package\":true}}");
        var deleted = await client.Clients.DeleteGrantAsync("c1", "g1");
        Assert.True(deleted.IsDeleted);
        Assert.True(deleted.StillGrantedByPackage);

        server.Responder = _ => StubServer.Respond(201,
            "{\"data\":{\"id\":\"acc1\",\"all_endpoints\":true},\"warnings\":[{\"code\":\"assignment_derives_nothing\",\"message\":\"m\"}]}");
        var added = await client.ApiPackages.AddEndpointAsync("p1", "a1", "e1");
        Assert.True(added.Endpoint.AllEndpoints);
        Assert.Equal(ErrorCode.AssignmentDerivesNothing, Assert.Single(added.Warnings).Code);

        server.Responder = _ => StubServer.Respond(200,
            "{\"data\":{\"id\":\"o1\",\"name\":\"Acme\",\"slug\":\"acme\",\"key\":{\"name\":\"ci\",\"scope\":\"write\"}}}");
        var organization = await client.GetOrganizationAsync();
        Assert.Equal("write", organization.Key!.Scope);
        Assert.Equal("acme", organization.Slug);
    }

    [Fact]
    public async Task Claim_invite_without_return_to_leaves_it_out()
    {
        var (client, server, _) = Create();
        server.Responder = _ => StubServer.Respond(201, "{\"data\":{\"client_id\":\"c1\"}}");
        await client.Clients.SendClaimInviteAsync("c1", "owner@initech.test");
        Assert.False(server.Requests[0].Json.ContainsKey("return_to"));
    }
}

public class ManagementPaginationTests
{
    [Fact]
    public async Task One_page()
    {
        var (client, server, _) = Create();
        server.Responder = _ => StubServer.Respond(200, "{\"data\":[{\"id\":\"x1\"},{\"id\":\"x2\"}],\"next_cursor\":\"cur2\"}");
        var page = await client.Clients.ListAsync();
        Assert.Equal(new[] { "x1", "x2" }, page.Select(c => c.Id));
        Assert.Equal("cur2", page.NextCursor);
        Assert.True(page.HasMore);
    }

    [Fact]
    public async Task Iterates_every_page_lazily()
    {
        var (client, server, _) = Create();
        server.Responder = r => r.Uri.Query.Contains("after=c2", StringComparison.Ordinal)
            ? StubServer.Respond(200, "{\"data\":[{\"id\":\"x3\"}],\"next_cursor\":null}")
            : StubServer.Respond(200, "{\"data\":[{\"id\":\"x1\"},{\"id\":\"x2\"}],\"next_cursor\":\"c2\"}");

        var all = client.Clients.ListAllAsync(limit: 2);
        Assert.Empty(server.Requests);

        var ids = new List<string?>();
        await foreach (var c in all)
        {
            ids.Add(c.Id);
        }

        Assert.Equal(new[] { "x1", "x2", "x3" }, ids);
        Assert.Equal(new[] { "limit=2", "limit=2&after=c2" }, server.Requests.Select(r => r.Uri.Query.TrimStart('?')));
    }

    [Fact]
    public async Task Iterates_a_nested_list_with_filters_and_the_managed_client_its_own()
    {
        var (client, server, _) = Create();
        server.Responder = _ => StubServer.Respond(200, "{\"data\":[{\"id\":\"x1\"}]}");
        await foreach (var _ in client.Credentials.ListAllAsync("ae1"))
        {
        }

        await foreach (var _ in client.ForManagedClient("mc1").Applications.ListAllAsync())
        {
        }

        await foreach (var _ in client.Endpoints.ListAllAsync("a1", "2"))
        {
        }

        Assert.Equal("/api/v1/credentials?application_environment_id=ae1", server.Requests[0].Uri.PathAndQuery);
        Assert.Equal("/api/v1/clients/mc1/applications", server.Requests[1].Uri.PathAndQuery);
        Assert.Equal("/api/v1/endpoints?application_id=a1&version=2", server.Requests[2].Uri.PathAndQuery);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    [InlineData(-1)]
    public async Task Refuses_a_bad_limit_without_a_request(int limit)
    {
        var (client, server, _) = Create();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Clients.ListAsync(limit));
        Assert.Throws<ArgumentOutOfRangeException>(() => client.Clients.ListAllAsync(limit));
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public async Task Accepts_the_limit_bounds(int limit)
    {
        var (client, server, _) = Create();
        server.Responder = _ => StubServer.Respond(200, "{\"data\":[]}");
        await client.Clients.ListAsync(limit);
        Assert.Equal("limit=" + limit, server.Requests[0].Uri.Query.TrimStart('?'));
    }

    [Fact]
    public async Task A_repeated_cursor_stops_paging_loudly()
    {
        var (client, server, _) = Create();
        server.Responder = _ => StubServer.Respond(200, "{\"data\":[{\"id\":\"x1\"}],\"next_cursor\":\"same\"}");
        await Assert.ThrowsAsync<InvalidResponseException>(async () =>
        {
            await foreach (var _ in client.ApiPackages.ListAllAsync())
            {
            }
        });
        Assert.Equal(2, server.Requests.Count);
    }
}

public class ManagementRetryTests
{
    [Fact]
    public async Task Each_post_gets_its_own_generated_key_and_the_callers_key_is_sent()
    {
        var (client, server, _) = Create();
        server.Responder = _ => StubServer.Respond(201, "{\"data\":{\"id\":\"x\"}}");
        await client.ApiPackages.CreateAsync("a");
        await client.ApiPackages.CreateAsync("b");
        await client.ApiPackages.CreateAsync("c", idempotencyKey: "my-key");
        Assert.NotEqual(server.Requests[0].Header("Idempotency-Key"), server.Requests[1].Header("Idempotency-Key"));
        Assert.Equal("my-key", server.Requests[2].Header("Idempotency-Key"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Refuses_a_bad_idempotency_key_without_a_request(string key)
    {
        var (client, server, _) = Create();
        await Assert.ThrowsAsync<ArgumentException>(() => client.ApiPackages.CreateAsync("a", idempotencyKey: key));
        await Assert.ThrowsAsync<ArgumentException>(() => client.ApiPackages.CreateAsync("a", idempotencyKey: new string('k', 256)));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task The_same_generated_key_is_reused_on_retry_after_a_5xx()
    {
        var (client, server, sleeps) = Create();
        var calls = 0;
        server.Responder = _ => ++calls == 1 ? StubServer.Respond(500, ErrorBody("internal_server_error")) : StubServer.Respond(201, "{\"data\":{\"id\":\"x\"}}");
        await client.Credentials.CreateAsync("ae1");
        Assert.Equal(2, server.Requests.Count);
        Assert.Equal(server.Requests[0].Header("Idempotency-Key"), server.Requests[1].Header("Idempotency-Key"));
        Assert.Equal(new[] { TimeSpan.FromSeconds(0.5) }, sleeps);
    }

    [Fact]
    public async Task The_callers_key_is_reused_after_429_and_in_progress()
    {
        var (client, server, sleeps) = Create();
        var answers = new Queue<HttpResponseMessage>(new[]
        {
            StubServer.Respond(429, ErrorBody("rate_limited"), new Dictionary<string, string> { ["Retry-After"] = "3" }),
            StubServer.Respond(409, ErrorBody("idempotency_request_in_progress")),
            StubServer.Respond(201, "{\"data\":{\"id\":\"x\"}}"),
        });
        server.Responder = _ => answers.Dequeue();
        await client.ApiPackages.CreateAsync("a", idempotencyKey: "k1");
        Assert.All(server.Requests, r => Assert.Equal("k1", r.Header("Idempotency-Key")));
        Assert.Equal(new[] { TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1) }, sleeps);
    }

    [Fact]
    public async Task A_lost_connection_on_post_is_retried_with_the_same_key_then_raised()
    {
        var (client, server, sleeps) = Create();
        server.Responder = _ => throw new HttpRequestException("reset");
        var ex = await Assert.ThrowsAsync<ManagementConnectionException>(() => client.ApiPackages.CreateAsync("a"));
        Assert.Equal(ErrorCode.ConnectionError, ex.Code);
        Assert.Null(ex.Status);
        Assert.Equal(3, server.Requests.Count);
        Assert.Single(server.Requests.Select(r => r.Header("Idempotency-Key")).Distinct());
        Assert.Equal(new[] { TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1) }, sleeps);
        Assert.DoesNotContain("reset", ex.Message);
    }

    [Fact]
    public async Task Replay_unavailable_is_not_retried_and_says_to_read_the_resource()
    {
        var (client, server, sleeps) = Create();
        server.Responder = _ => StubServer.Respond(409, ErrorBody("idempotency_replay_unavailable", "Gone."));
        var ex = await Assert.ThrowsAsync<IdempotencyReplayUnavailableException>(() => client.Credentials.RotateAsync("cr1"));
        Assert.IsAssignableFrom<ConflictException>(ex);
        Assert.StartsWith("Gone. The first request with this Idempotency-Key succeeded", ex.ApiMessage);
        Assert.Contains("create a new one with a new key", ex.ApiMessage);
        Assert.Single(server.Requests);
        Assert.Empty(sleeps);
    }

    [Fact]
    public async Task Retries_429_a_bounded_number_of_times()
    {
        var (client, server, sleeps) = Create();
        server.Responder = _ => StubServer.Respond(429, ErrorBody("rate_limited"), new Dictionary<string, string> { ["Retry-After"] = "1" });
        var ex = await Assert.ThrowsAsync<RateLimitedException>(() => client.GetOrganizationAsync());
        Assert.Equal(1, ex.RetryAfter);
        Assert.Equal(3, server.Requests.Count);
        Assert.Equal(2, sleeps.Count);
    }

    [Fact]
    public async Task Retries_are_configurable_and_can_be_turned_off()
    {
        var (client, server, _) = Create(maxRetries: 4);
        server.Responder = _ => StubServer.Respond(503, ErrorBody("audit_unavailable"));
        await Assert.ThrowsAsync<ServiceUnavailableException>(() => client.GetOrganizationAsync());
        Assert.Equal(5, server.Requests.Count);

        var (off, offServer, sleeps) = Create(maxRetries: 0);
        offServer.Responder = _ => StubServer.Respond(503, ErrorBody("audit_unavailable"));
        await Assert.ThrowsAsync<ServiceUnavailableException>(() => off.GetOrganizationAsync());
        Assert.Single(offServer.Requests);
        Assert.Empty(sleeps);
    }

    [Fact]
    public async Task A_retry_after_longer_than_max_retry_wait_is_not_waited_out()
    {
        var (client, server, sleeps) = Create(maxRetryWait: TimeSpan.FromSeconds(10));
        server.Responder = _ => StubServer.Respond(429, ErrorBody("rate_limited"), new Dictionary<string, string> { ["Retry-After"] = "30" });
        var ex = await Assert.ThrowsAsync<RateLimitedException>(() => client.GetOrganizationAsync());
        Assert.Equal(30, ex.RetryAfter);
        Assert.Single(server.Requests);
        Assert.Empty(sleeps);
    }

    [Fact]
    public void Retry_after_parses_seconds_and_http_dates()
    {
        Assert.Equal(5, ManagementTransport.RetryAfterSeconds("5"));
        Assert.Equal(0, ManagementTransport.RetryAfterSeconds("-3"));
        Assert.Null(ManagementTransport.RetryAfterSeconds("soon"));
        Assert.Null(ManagementTransport.RetryAfterSeconds(null));
        var date = DateTimeOffset.UtcNow.AddSeconds(20).ToString("r", System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(ManagementTransport.RetryAfterSeconds(date)!.Value, 15, 21);
        Assert.Equal(0, ManagementTransport.RetryAfterSeconds("Thu, 01 Jan 2015 00:00:00 GMT"));
    }

    [Fact]
    public async Task A_429_without_retry_after_backs_off()
    {
        var (client, server, sleeps) = Create();
        server.Responder = _ => StubServer.Respond(429, ErrorBody("rate_limited"));
        await Assert.ThrowsAsync<RateLimitedException>(() => client.GetOrganizationAsync());
        Assert.Equal(new[] { TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1) }, sleeps);
    }

    [Fact]
    public async Task Patch_is_retried_after_429_but_never_after_a_5xx_or_a_lost_connection()
    {
        var (client, server, _) = Create();
        var calls = 0;
        server.Responder = _ => ++calls == 1 ? StubServer.Respond(429, ErrorBody("rate_limited")) : StubServer.Respond(200, "{\"data\":{\"id\":\"c1\"}}");
        await client.Clients.UpdateAsync("c1", "o@x.test");
        Assert.Equal(2, server.Requests.Count);

        var (c2, s2, sleeps2) = Create();
        s2.Responder = _ => StubServer.Respond(502, ErrorBody("internal_server_error"));
        await Assert.ThrowsAsync<ServerErrorException>(() => c2.Clients.UpdateAsync("c1", "o@x.test"));
        Assert.Single(s2.Requests);
        Assert.Empty(sleeps2);

        var (c3, s3, _) = Create();
        s3.Responder = _ => throw new HttpRequestException("reset");
        await Assert.ThrowsAsync<ManagementConnectionException>(() => c3.Applications.UpdateAsync("a1", "n"));
        Assert.Single(s3.Requests);
    }

    [Fact]
    public async Task Get_and_delete_are_retried_after_a_5xx()
    {
        var (client, server, _) = Create();
        var calls = 0;
        server.Responder = r => ++calls % 2 == 1 ? StubServer.Respond(500, "") : StubServer.Respond(200, r.Method == HttpMethod.Get ? "{\"data\":{\"id\":\"e1\"}}" : "{\"data\":{\"id\":\"e1\",\"deleted\":true}}");
        await client.Environments.GetAsync("e1");
        await client.Environments.DeleteAsync("e1");
        Assert.Equal(4, server.Requests.Count);
    }

    [Fact]
    public async Task A_4xx_is_not_retried()
    {
        var (client, server, sleeps) = Create();
        server.Responder = _ => StubServer.Respond(422, ErrorBody("has_dependents"));
        await Assert.ThrowsAsync<RequestRefusedException>(() => client.Applications.DeleteAsync("a1"));
        Assert.Single(server.Requests);
        Assert.Empty(sleeps);
    }
}

public class ManagementErrorTests
{
    public static readonly Dictionary<string, int> DocumentedCodes = new()
    {
        ["missing_key"] = 401, ["invalid_key"] = 401, ["runtime_credential_refused"] = 401, ["insufficient_scope"] = 403,
        ["audit_unavailable"] = 503, ["rate_limited"] = 429, ["plan_limit"] = 402, ["validation_failed"] = 422,
        ["not_found"] = 404, ["invalid_pagination"] = 400, ["invalid_filter"] = 422, ["invalid_idempotency_key"] = 400,
        ["idempotency_key_reused"] = 422, ["idempotency_request_in_progress"] = 409,
        ["idempotency_replay_unavailable"] = 409, ["bad_request"] = 400, ["internal_server_error"] = 500,
        ["has_dependents"] = 422, ["protected"] = 422, ["invalid_environment_base_urls"] = 422, ["api_package_assigned"] = 422,
        ["intake_sync_failed"] = 422, ["delete_refused"] = 422, ["intake_credential"] = 409, ["intake_rejected"] = 422,
        ["intake_unavailable"] = 503, ["invalid_contacts"] = 422, ["invalid_packages"] = 422, ["invalid_grants"] = 422,
        ["invalid_managed"] = 422, ["client_not_accepted"] = 422, ["client_accepted"] = 422, ["client_not_managed"] = 422,
        ["already_a_member"] = 422, ["already_invited"] = 409, ["invite_accepted"] = 422, ["invite_not_open"] = 422,
        ["invite_rate_limited"] = 429, ["not_an_email_invite"] = 422, ["client_being_removed"] = 422,
        ["client_not_removable"] = 422, ["managed_client_has_credentials"] = 422, ["api_package_not_found"] = 422,
        ["environment_not_found"] = 422, ["already_assigned"] = 422, ["nothing_published_in_environment"] = 422,
        ["application_not_found"] = 422, ["endpoint_not_found"] = 422, ["environment_not_in_application"] = 422,
        ["already_granted"] = 422, ["grant_revoked_concurrently"] = 409, ["return_to_not_registered"] = 422,
        ["return_url_not_registered"] = 422, ["owner_email_missing"] = 422,
    };

    private static readonly Dictionary<int, Type> ClassByStatus = new()
    {
        [400] = typeof(BadRequestException), [401] = typeof(ManagementAuthenticationException), [402] = typeof(PlanLimitException),
        [403] = typeof(InsufficientScopeException), [404] = typeof(NotFoundException), [409] = typeof(ConflictException),
        [422] = typeof(RequestRefusedException), [429] = typeof(RateLimitedException), [500] = typeof(ServerErrorException),
        [503] = typeof(ServiceUnavailableException),
    };

    public static TheoryData<string, int> Documented
    {
        get
        {
            var data = new TheoryData<string, int>();
            foreach (var (code, status) in DocumentedCodes.OrderBy(c => c.Key, StringComparer.Ordinal))
            {
                data.Add(code, status);
            }

            return data;
        }
    }

    [Fact]
    public void Error_code_lists_exactly_the_documented_codes()
    {
        var sdkOwn = new[] { "connection_error", "request_error", "invalid_response", "assignment_derives_nothing" };
        Assert.Equal(DocumentedCodes.Keys.OrderBy(c => c, StringComparer.Ordinal), ErrorCode.All.Except(sdkOwn).OrderBy(c => c, StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Documented))]
    public async Task Each_documented_code_is_raised_as_a_class_of_its_status(string code, int status)
    {
        var (client, server, _) = Create(maxRetries: 0);
        server.Responder = _ => StubServer.Respond(status, ErrorBody(code));
        var ex = await Assert.ThrowsAnyAsync<ManagementApiException>(() => client.GetOrganizationAsync());
        var expected = code == "validation_failed" ? typeof(ValidationFailedException) : ClassByStatus[status];
        Assert.IsAssignableFrom(expected, ex);
        Assert.Equal(code, ex.Code);
        Assert.Equal(status, ex.Status);
    }

    [Fact]
    public async Task Not_found_names_the_request()
    {
        var (client, server, _) = Create();
        server.Responder = _ => StubServer.Respond(404, ErrorBody("not_found", "No such client."));
        var ex = await Assert.ThrowsAsync<NotFoundException>(() => client.Clients.GetAsync("c9"));
        Assert.Equal("404 not_found: No such client. (GET /clients/c9)", ex.Message);
        Assert.Equal("GET", ex.Method);
        Assert.Equal("/clients/c9", ex.Path);
    }

    [Fact]
    public async Task Validation_failed_carries_details()
    {
        var (client, server, _) = Create();
        server.Responder = _ => StubServer.Respond(422, ErrorBody("validation_failed", "Invalid.", "{\"name\":[\"can't be blank\"]}"));
        var ex = await Assert.ThrowsAsync<ValidationFailedException>(() => client.ApiPackages.CreateAsync(""));
        Assert.Equal("can't be blank", ex.Details!["name"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task An_unknown_code_still_surfaces_and_an_unknown_status_is_the_base_error()
    {
        var (client, server, _) = Create();
        server.Responder = _ => StubServer.Respond(422, ErrorBody("brand_new_refusal", "New."));
        var refused = await Assert.ThrowsAsync<RequestRefusedException>(() => client.Clients.CreateGrantAsync("c1", "a1", "e1"));
        Assert.Equal("brand_new_refusal", refused.Code);
        Assert.Equal("New.", refused.ApiMessage);

        server.Responder = _ => StubServer.Respond(418, ErrorBody("teapot"));
        var teapot = await Assert.ThrowsAsync<ManagementApiException>(() => client.GetOrganizationAsync());
        Assert.Equal(typeof(ManagementApiException), teapot.GetType());
        Assert.Equal("teapot", teapot.Code);
    }

    [Fact]
    public async Task A_non_json_or_differently_shaped_error_body()
    {
        var (client, server, _) = Create(maxRetries: 0);
        server.Responder = _ =>
        {
            var response = new HttpResponseMessage((System.Net.HttpStatusCode)502) { Content = new StringContent("<html>Bad Gateway</html>") };
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/html");
            return response;
        };
        var ex = await Assert.ThrowsAsync<ServerErrorException>(() => client.GetOrganizationAsync());
        Assert.Equal("http_502", ex.Code);
        Assert.Contains("text/html", ex.ApiMessage);

        server.Responder = _ => StubServer.Respond(404, "{\"errors\":{\"detail\":\"Not Found\"}}");
        Assert.Equal("http_404", (await Assert.ThrowsAsync<NotFoundException>(() => client.GetOrganizationAsync())).Code);
    }

    [Fact]
    public async Task A_success_body_that_is_not_json_or_lacks_data_is_invalid()
    {
        var (client, server, _) = Create();
        server.Responder = _ => StubServer.Respond(200, "ok");
        await Assert.ThrowsAsync<InvalidResponseException>(() => client.GetOrganizationAsync());
        server.Responder = _ => StubServer.Respond(200, "{\"items\":[]}");
        await Assert.ThrowsAsync<InvalidResponseException>(() => client.Clients.ListAsync());
    }

    [Fact]
    public async Task Any_other_request_error_is_named_by_class_only_and_never_carries_the_key()
    {
        var (client, server, _) = Create();
        server.Responder = _ => throw new FormatException("bad header value: 'Bearer " + Key + "'");
        var ex = await Assert.ThrowsAsync<ManagementApiException>(() => client.GetOrganizationAsync());
        Assert.Equal(ErrorCode.RequestError, ex.Code);
        Assert.Contains("FormatException", ex.Message);
        Assert.DoesNotContain(Key, ex.ToString());
        Assert.Null(ex.InnerException);
        Assert.Single(server.Requests);

        server.Responder = _ => StubServer.Respond(401, ErrorBody("invalid_key", "The key is invalid."));
        var auth = await Assert.ThrowsAsync<ManagementAuthenticationException>(() => client.GetOrganizationAsync());
        Assert.DoesNotContain(Key, auth.ToString());
    }

    [Fact]
    public async Task Portal_session_refusals_and_a_reused_key()
    {
        var (client, server, sleeps) = Create();
        server.Responder = _ => StubServer.Respond(422, ErrorBody("client_not_managed"));
        await Assert.ThrowsAsync<RequestRefusedException>(() => client.Clients.CreatePortalSessionAsync("c1"));

        server.Responder = _ => StubServer.Respond(409, ErrorBody("idempotency_replay_unavailable", "Used."));
        var ex = await Assert.ThrowsAsync<IdempotencyReplayUnavailableException>(() => client.Clients.CreatePortalSessionAsync("c1", idempotencyKey: "k"));
        Assert.Contains("for a portal session, create a new one with a new key", ex.ApiMessage);
        Assert.Empty(sleeps);
    }
}

public class ManagementLoggingTests
{
    private sealed class ListProvider : Microsoft.Extensions.Logging.ILoggerProvider, Microsoft.Extensions.Logging.ILogger
    {
        public List<string> Lines { get; } = new();

        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => this;

        public void Dispose()
        {
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Lines)
            {
                Lines.Add(formatter(state, exception) + exception);
            }
        }
    }

    [Fact]
    public async Task Neither_the_key_nor_a_secret_is_logged()
    {
        var provider = new ListProvider();
        using var factory = Microsoft.Extensions.Logging.LoggerFactory.Create(b => b.AddProvider(provider).SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Trace));
        var calls = 0;
        var server = new StubServer
        {
            Responder = _ => ++calls switch
            {
                1 => StubServer.Respond(503, ErrorBody("audit_unavailable")),
                2 => throw new HttpRequestException("Bearer " + Key),
                _ => StubServer.Respond(201, "{\"data\":{\"id\":\"cr1\",\"client_secret\":\"sek-very-secret\"}}"),
            },
        };
        using var client = new ManagementClient(new ManagementClientOptions
        {
            Key = Key,
            BaseUrl = Base,
            HttpMessageHandler = server,
            LoggerFactory = factory,
            Delay = (_, _) => Task.CompletedTask,
        });

        await client.Credentials.CreateAsync("ae1");
        Assert.NotEmpty(provider.Lines);
        Assert.All(provider.Lines, l =>
        {
            Assert.DoesNotContain(Key, l);
            Assert.DoesNotContain("sek-very-secret", l);
        });
    }
}
