using System.Text.Json.Nodes;
using EndPointBlank.Management;

namespace EndPointBlank.Tests.Management;

/// <summary>
/// <see cref="ManagementClient"/> against a stubbed HTTP layer: every resource method's method, path, query and
/// body; pagination; Idempotency-Key generation and reuse; retries; error mapping; and that the only credential
/// ever sent is the management key, as a Bearer token (port of the Python suite's tests/management/test_client.py).
/// </summary>
public class ManagementClientTests
{
    public const string Key = "epb_mk_test_9f8e7d6c5b4a";
    public const string Base = "https://portal.test";

    private const string One = "{\"data\":{\"id\":\"x1\"}}";
    private const string PageBody = "{\"data\":[{\"id\":\"x1\"},{\"id\":\"x2\"}],\"next_cursor\":\"cur2\"}";
    private const string DeletedBody = "{\"data\":{\"id\":\"x1\",\"deleted\":true}}";

    internal sealed record Scope(ApplicationsResource Applications, EnvironmentsResource Environments, CredentialsResource Credentials);

    internal sealed record Case(string Method, string Path, string Query, string? Body, int Status, string Answer, Type Result, Func<ManagementClient, Task<object>> Call);

    internal sealed record OrgCase(string Method, string Path, string Query, string? Body, int Status, string Answer, Type Result, Func<Scope, Task<object>> Call);

    private static async Task<object> Box<T>(Task<T> task) => (await task)!;

    internal static readonly Dictionary<string, Case> Cases = new()
    {
        ["get_organization"] = new("GET", "/organization", "", null, 200,
            "{\"data\":{\"id\":\"o1\",\"name\":\"Acme\",\"domain\":\"acme.test\",\"slug\":\"acme\",\"key\":{\"name\":\"ci\",\"scope\":\"write\"}}}",
            typeof(Organization), m => Box(m.GetOrganizationAsync())),
        ["list_api_packages"] = new("GET", "/api_packages", "limit=2&after=c1", null, 200, PageBody, typeof(Page<ApiPackage>), m => Box(m.ApiPackages.ListAsync(2, "c1"))),
        ["get_api_package"] = new("GET", "/api_packages/p1", "", null, 200, One, typeof(ApiPackage), m => Box(m.ApiPackages.GetAsync("p1"))),
        ["create_api_package"] = new("POST", "/api_packages", "", "{\"name\":\"Gold\"}", 201, One, typeof(ApiPackage), m => Box(m.ApiPackages.CreateAsync("Gold"))),
        ["update_api_package"] = new("PATCH", "/api_packages/p1", "", "{\"name\":\"Silver\"}", 200, One, typeof(ApiPackage), m => Box(m.ApiPackages.UpdateAsync("p1", "Silver"))),
        ["delete_api_package"] = new("DELETE", "/api_packages/p1", "", null, 200, DeletedBody, typeof(Deleted), m => Box(m.ApiPackages.DeleteAsync("p1"))),
        ["list_package_endpoints"] = new("GET", "/api_packages/p1/endpoints", "", null, 200, PageBody, typeof(Page<PackageEndpoint>), m => Box(m.ApiPackages.ListEndpointsAsync("p1"))),
        ["add_package_endpoint"] = new("POST", "/api_packages/p1/endpoints", "",
            "{\"application_id\":\"a1\",\"environment_id\":\"e1\",\"endpoint_id\":\"ep1\"}", 201,
            "{\"data\":{\"id\":\"acc1\",\"all_endpoints\":false},\"warnings\":[]}", typeof(PackageEndpointAdded),
            m => Box(m.ApiPackages.AddEndpointAsync("p1", "a1", "e1", "ep1"))),
        ["add_package_endpoint all endpoints"] = new("POST", "/api_packages/p1/endpoints", "",
            "{\"application_id\":\"a1\",\"environment_id\":\"e1\"}", 201,
            "{\"data\":{\"id\":\"acc1\",\"all_endpoints\":true},\"warnings\":[]}", typeof(PackageEndpointAdded),
            m => Box(m.ApiPackages.AddEndpointAsync("p1", "a1", "e1"))),
        ["remove_package_endpoint"] = new("DELETE", "/api_packages/p1/endpoints/acc1", "", null, 200,
            "{\"data\":{\"id\":\"acc1\",\"deleted\":true},\"warnings\":[]}", typeof(Deleted), m => Box(m.ApiPackages.RemoveEndpointAsync("p1", "acc1"))),
        ["list_endpoints"] = new("GET", "/endpoints", "limit=10&application_id=a1&version=1.0.0", null, 200, PageBody, typeof(Page<ApplicationEndpoint>),
            m => Box(m.Endpoints.ListAsync("a1", "1.0.0", 10))),
        ["list_clients"] = new("GET", "/clients", "", null, 200, PageBody, typeof(Page<Client>), m => Box(m.Clients.ListAsync())),
        ["get_client"] = new("GET", "/clients/c1", "", null, 200, One, typeof(Client), m => Box(m.Clients.GetAsync("c1"))),
        ["create_client invite"] = new("POST", "/clients", "",
            "{\"name\":\"Globex\",\"contacts\":[{\"email\":\"a@globex.test\",\"first_name\":\"A\",\"last_name\":\"B\"}]," +
            "\"packages\":[{\"api_package_id\":\"p1\",\"environment_id\":\"e1\"}],\"grants\":[{\"target_application_id\":\"a1\",\"environment_id\":\"e1\"}]}",
            201, "{\"data\":{\"id\":\"c1\",\"status\":\"pending\",\"invite_code\":\"INV\"}}", typeof(Client),
            m => Box(m.Clients.CreateAsync(
                "Globex",
                new[] { new ContactInput("a@globex.test", "A", "B") },
                new[] { new PackageInput("p1", "e1") },
                new[] { new GrantInput("a1", "e1") }))),
        ["create_managed_client"] = new("POST", "/clients", "", "{\"name\":\"Initech\",\"managed\":true}", 201,
            "{\"data\":{\"id\":\"c1\",\"managed\":true,\"status\":\"accepted\"}}", typeof(Client), m => Box(m.Clients.CreateManagedAsync("Initech"))),
        ["create_managed_client with owner_email"] = new("POST", "/clients", "", "{\"name\":\"Initech\",\"managed\":true,\"owner_email\":\"owner@initech.test\"}", 201,
            "{\"data\":{\"id\":\"c1\",\"managed\":true,\"owner_email\":\"owner@initech.test\"}}", typeof(Client),
            m => Box(m.Clients.CreateManagedAsync("Initech", ownerEmail: "owner@initech.test"))),
        ["create_client managed with owner_email"] = new("POST", "/clients", "", "{\"name\":\"Initech\",\"managed\":true,\"owner_email\":\"owner@initech.test\"}", 201,
            "{\"data\":{\"id\":\"c1\",\"managed\":true}}", typeof(Client), m => Box(m.Clients.CreateAsync("Initech", managed: true, ownerEmail: "owner@initech.test"))),
        ["update_client"] = new("PATCH", "/clients/c1", "", "{\"owner_email\":\"new-owner@initech.test\"}", 200,
            "{\"data\":{\"id\":\"c1\",\"owner_email\":\"new-owner@initech.test\"}}", typeof(Client), m => Box(m.Clients.UpdateAsync("c1", "new-owner@initech.test"))),
        ["delete_client"] = new("DELETE", "/clients/c1", "", null, 200, DeletedBody, typeof(Deleted), m => Box(m.Clients.DeleteAsync("c1"))),
        ["send_claim_invite"] = new("POST", "/clients/c1/claim_invites", "", "{\"email\":\"owner@initech.test\"}", 201,
            "{\"data\":{\"client_id\":\"c1\",\"email\":\"owner@initech.test\"}}", typeof(ClaimInvite), m => Box(m.Clients.SendClaimInviteAsync("c1", "owner@initech.test"))),
        ["send_claim_invite with return_to"] = new("POST", "/clients/c1/claim_invites", "",
            "{\"email\":\"owner@initech.test\",\"return_to\":\"https://app.example.test/welcome\"}", 201,
            "{\"data\":{\"client_id\":\"c1\",\"email\":\"owner@initech.test\"}}", typeof(ClaimInvite),
            m => Box(m.Clients.SendClaimInviteAsync("c1", "owner@initech.test", "https://app.example.test/welcome"))),
        ["create_portal_session"] = new("POST", "/clients/c1/portal_sessions", "", null, 201,
            "{\"data\":{\"client_id\":\"c1\",\"url\":\"https://portal.test/managed/sessions/abc\",\"expires_at\":\"2026-10-07T12:01:00Z\",\"return_url\":null}}",
            typeof(PortalSession), m => Box(m.Clients.CreatePortalSessionAsync("c1"))),
        ["create_portal_session with return_url"] = new("POST", "/clients/c1/portal_sessions", "",
            "{\"return_url\":\"https://provider.test/portal/credential/claimed\"}", 201,
            "{\"data\":{\"client_id\":\"c1\",\"url\":\"https://portal.test/managed/sessions/abc\"}}", typeof(PortalSession),
            m => Box(m.Clients.CreatePortalSessionAsync("c1", "https://provider.test/portal/credential/claimed"))),
        ["list_client_packages"] = new("GET", "/clients/c1/packages", "", null, 200, PageBody, typeof(Page<PackageAssignment>), m => Box(m.Clients.ListPackagesAsync("c1"))),
        ["assign_package"] = new("POST", "/clients/c1/packages", "", "{\"api_package_id\":\"p1\",\"environment_id\":\"e1\"}", 201,
            "{\"data\":{\"id\":\"as1\",\"status\":\"active\"}}", typeof(PackageAssignment), m => Box(m.Clients.AssignPackageAsync("c1", "p1", "e1"))),
        ["update_client_package"] = new("PATCH", "/clients/c1/packages/as1", "", "{\"environment_id\":\"e2\"}", 200, One, typeof(PackageAssignment),
            m => Box(m.Clients.UpdatePackageAsync("c1", "as1", "e2"))),
        ["unassign_package"] = new("DELETE", "/clients/c1/packages/as1", "", null, 200, DeletedBody, typeof(Deleted), m => Box(m.Clients.UnassignPackageAsync("c1", "as1"))),
        ["list_client_grants"] = new("GET", "/clients/c1/grants", "", null, 200, PageBody, typeof(Page<Grant>), m => Box(m.Clients.ListGrantsAsync("c1"))),
        ["create_client_grant"] = new("POST", "/clients/c1/grants", "",
            "{\"target_application_id\":\"a1\",\"environment_id\":\"e1\",\"target_endpoint_id\":\"ep1\"}", 201, One, typeof(Grant),
            m => Box(m.Clients.CreateGrantAsync("c1", "a1", "e1", "ep1"))),
        ["delete_client_grant"] = new("DELETE", "/clients/c1/grants/g1", "", null, 200,
            "{\"data\":{\"id\":\"g1\",\"deleted\":true,\"still_granted_by_package\":true}}", typeof(Deleted), m => Box(m.Clients.DeleteGrantAsync("c1", "g1"))),
    };

    internal static readonly Dictionary<string, OrgCase> OrgCases = new()
    {
        ["list_applications"] = new("GET", "/applications", "limit=5", null, 200, PageBody, typeof(Page<Application>), s => Box(s.Applications.ListAsync(5))),
        ["get_application"] = new("GET", "/applications/a1", "", null, 200, One, typeof(Application), s => Box(s.Applications.GetAsync("a1"))),
        ["create_application"] = new("POST", "/applications", "",
            "{\"name\":\"Orders\",\"environment_base_urls\":{\"e1\":\"https://orders.test\"},\"public\":false}", 201, One, typeof(Application),
            s => Box(s.Applications.CreateAsync("Orders", new Dictionary<string, string> { ["e1"] = "https://orders.test" }, @public: false))),
        ["update_application"] = new("PATCH", "/applications/a1", "", "{\"name\":\"Orders v2\"}", 200, One, typeof(Application), s => Box(s.Applications.UpdateAsync("a1", "Orders v2"))),
        ["delete_application"] = new("DELETE", "/applications/a1", "", null, 200, DeletedBody, typeof(Deleted), s => Box(s.Applications.DeleteAsync("a1"))),
        ["list_application_environments"] = new("GET", "/applications/a1/environments", "", null, 200, PageBody, typeof(Page<ApplicationEnvironment>),
            s => Box(s.Applications.ListEnvironmentsAsync("a1"))),
        ["create_application_environment"] = new("POST", "/applications/a1/environments", "", "{\"environment_id\":\"e1\",\"base_url\":\"https://orders.test\"}", 201, One,
            typeof(ApplicationEnvironment), s => Box(s.Applications.AddEnvironmentAsync("a1", "e1", "https://orders.test"))),
        ["delete_application_environment"] = new("DELETE", "/applications/a1/environments/ae1", "", null, 200, DeletedBody, typeof(Deleted),
            s => Box(s.Applications.RemoveEnvironmentAsync("a1", "ae1"))),
        ["list_environments"] = new("GET", "/environments", "", null, 200, PageBody, typeof(Page<OrganizationEnvironment>), s => Box(s.Environments.ListAsync())),
        ["get_environment"] = new("GET", "/environments/e1", "", null, 200, One, typeof(OrganizationEnvironment), s => Box(s.Environments.GetAsync("e1"))),
        ["create_environment"] = new("POST", "/environments", "", "{\"name\":\"Staging\",\"domain\":\"staging.test\",\"is_default\":false}", 201, One,
            typeof(OrganizationEnvironment), s => Box(s.Environments.CreateAsync("Staging", "staging.test", false))),
        ["update_environment"] = new("PATCH", "/environments/e1", "", "{\"domain\":\"stage.test\"}", 200, One, typeof(OrganizationEnvironment),
            s => Box(s.Environments.UpdateAsync("e1", domain: "stage.test"))),
        ["delete_environment"] = new("DELETE", "/environments/e1", "", null, 200, DeletedBody, typeof(Deleted), s => Box(s.Environments.DeleteAsync("e1"))),
        ["list_credentials"] = new("GET", "/credentials", "application_environment_id=ae1", null, 200, PageBody, typeof(Page<Credential>),
            s => Box(s.Credentials.ListAsync("ae1"))),
        ["get_credential"] = new("GET", "/credentials/cr1", "", null, 200, One, typeof(Credential), s => Box(s.Credentials.GetAsync("cr1"))),
        ["create_credential"] = new("POST", "/credentials", "", "{\"application_environment_id\":\"ae1\"}", 201,
            "{\"data\":{\"id\":\"cr1\",\"client_secret\":\"sek\"}}", typeof(Credential), s => Box(s.Credentials.CreateAsync("ae1"))),
        ["rotate_credential"] = new("POST", "/credentials/cr1/rotate", "", null, 200, "{\"data\":{\"id\":\"cr1\",\"client_secret\":\"sek2\"}}", typeof(Credential),
            s => Box(s.Credentials.RotateAsync("cr1"))),
        ["revoke_credential"] = new("DELETE", "/credentials/cr1", "", null, 200, DeletedBody, typeof(Deleted), s => Box(s.Credentials.RevokeAsync("cr1"))),
    };

    public static TheoryData<string> CaseNames => new(Cases.Keys);

    public static TheoryData<string> OrgCaseNames => new(OrgCases.Keys);

    internal static (ManagementClient Client, StubServer Server, List<TimeSpan> Sleeps) Create(int maxRetries = 2, TimeSpan? maxRetryWait = null)
    {
        var server = new StubServer();
        var sleeps = new List<TimeSpan>();
        var client = new ManagementClient(new ManagementClientOptions
        {
            Key = Key,
            BaseUrl = Base,
            MaxRetries = maxRetries,
            MaxRetryWait = maxRetryWait ?? TimeSpan.FromSeconds(60),
            HttpMessageHandler = server,
            Delay = (delay, _) =>
            {
                sleeps.Add(delay);
                return Task.CompletedTask;
            },
        });
        return (client, server, sleeps);
    }

    internal static string ErrorBody(string code, string message = "msg", string? details = null) =>
        "{\"error\":{\"code\":\"" + code + "\",\"message\":\"" + message + "\"" + (details is null ? "" : ",\"details\":" + details) + "}}";

    private static async Task<object> Check(StubServer server, string prefix, string method, string path, string query, string? body, int status, string answer, Type result, Func<Task<object>> call)
    {
        server.Responder = _ => StubServer.Respond(status, answer);
        var value = await call();
        var request = Assert.Single(server.Requests);
        Assert.Equal(method, request.Method.Method);
        Assert.Equal("/api/v1" + prefix + path, request.Uri.AbsolutePath);
        Assert.Equal(query, request.Uri.Query.TrimStart('?'));
        if (body is null)
        {
            Assert.Null(request.Body);
        }
        else
        {
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(body), JsonNode.Parse(request.Body!)), request.Body);
            Assert.StartsWith("application/json", request.Header("Content-Type"));
        }

        Assert.IsType(result, value);
        if (method == "POST")
        {
            var key = request.Header("Idempotency-Key")!;
            Assert.True(Guid.TryParse(key, out _), key);
            Assert.Equal('4', key[14]);
        }
        else
        {
            Assert.Null(request.Header("Idempotency-Key"));
        }

        Assert.Equal("Bearer " + Key, request.Header("Authorization"));
        return value;
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task Resource_method(string name)
    {
        var (client, server, _) = Create();
        var c = Cases[name];
        await Check(server, "", c.Method, c.Path, c.Query, c.Body, c.Status, c.Answer, c.Result, () => c.Call(client));
    }

    [Theory]
    [MemberData(nameof(OrgCaseNames))]
    public async Task Organization_resource_method(string name)
    {
        var (client, server, _) = Create();
        var c = OrgCases[name];
        var scope = new Scope(client.Applications, client.Environments, client.Credentials);
        await Check(server, "", c.Method, c.Path, c.Query, c.Body, c.Status, c.Answer, c.Result, () => c.Call(scope));
    }

    [Theory]
    [MemberData(nameof(OrgCaseNames))]
    public async Task Managed_client_method_is_scoped_under_the_client(string name)
    {
        var (client, server, _) = Create();
        var c = OrgCases[name];
        var managed = client.ForManagedClient("mc1");
        Assert.Equal("mc1", managed.ClientId);
        var scope = new Scope(managed.Applications, managed.Environments, managed.Credentials);
        await Check(server, "/clients/mc1", c.Method, c.Path, c.Query, c.Body, c.Status, c.Answer, c.Result, () => c.Call(scope));
    }
}
