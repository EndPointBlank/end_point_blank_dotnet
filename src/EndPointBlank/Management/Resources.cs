using System.Text.Json.Nodes;

namespace EndPointBlank.Management;

/// <summary><c>/api_packages</c>: API packages and the endpoints each publishes.</summary>
public sealed class ApiPackagesResource : ManagementResource
{
    internal ApiPackagesResource(ManagementTransport transport) : base(transport, string.Empty)
    {
    }

    /// <summary>One page of API packages.</summary>
    /// <param name="limit">1 to 100 (the server defaults to 50).</param>
    /// <param name="after">The previous page's <see cref="Page{T}.NextCursor"/>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The page.</returns>
    public Task<Page<ApiPackage>> ListAsync(int? limit = null, string? after = null, CancellationToken cancellationToken = default) =>
        PageAsync(o => new ApiPackage(o), "/api_packages", limit, after, cancellationToken);

    /// <summary>Every API package, fetching pages of <paramref name="limit"/> as it goes.</summary>
    /// <param name="limit">The page size, 1 to 100.</param>
    /// <returns>The packages.</returns>
    public IAsyncEnumerable<ApiPackage> ListAllAsync(int? limit = null) => All((l, a, ct) => ListAsync(l, a, ct), limit);

    /// <summary>One API package.</summary>
    /// <param name="apiPackageId">The id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The package.</returns>
    public async Task<ApiPackage> GetAsync(string apiPackageId, CancellationToken cancellationToken = default) =>
        new(await CallAsync(HttpMethod.Get, "/api_packages/" + Seg(apiPackageId, nameof(apiPackageId)), null, null, cancellationToken).ConfigureAwait(false));

    /// <summary>Creates an API package.</summary>
    /// <param name="name">The name.</param>
    /// <param name="idempotencyKey">The Idempotency-Key to send; a new UUID by default.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The package.</returns>
    public async Task<ApiPackage> CreateAsync(string name, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        new(await CallAsync(HttpMethod.Post, "/api_packages", new JsonObject { ["name"] = name }, idempotencyKey, cancellationToken).ConfigureAwait(false));

    /// <summary>Renames an API package. Not retried after a 5xx or a lost connection.</summary>
    /// <param name="apiPackageId">The id.</param>
    /// <param name="name">The new name.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The package.</returns>
    public async Task<ApiPackage> UpdateAsync(string apiPackageId, string name, CancellationToken cancellationToken = default) =>
        new(await CallAsync(HttpMethod.Patch, "/api_packages/" + Seg(apiPackageId, nameof(apiPackageId)), new JsonObject { ["name"] = name }, null, cancellationToken).ConfigureAwait(false));

    /// <summary>Deletes an API package; refused with <c>api_package_assigned</c> while a client holds it.</summary>
    /// <param name="apiPackageId">The id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The deletion.</returns>
    public Task<Deleted> DeleteAsync(string apiPackageId, CancellationToken cancellationToken = default) =>
        DeletedAsync("/api_packages/" + Seg(apiPackageId, nameof(apiPackageId)), cancellationToken);

    /// <summary>One page of what a package publishes.</summary>
    /// <param name="apiPackageId">The package.</param>
    /// <param name="limit">1 to 100.</param>
    /// <param name="after">The previous page's cursor.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The page.</returns>
    public Task<Page<PackageEndpoint>> ListEndpointsAsync(string apiPackageId, int? limit = null, string? after = null, CancellationToken cancellationToken = default) =>
        PageAsync(o => new PackageEndpoint(o), $"/api_packages/{Seg(apiPackageId, nameof(apiPackageId))}/endpoints", limit, after, cancellationToken);

    /// <summary>Everything a package publishes.</summary>
    /// <param name="apiPackageId">The package.</param>
    /// <param name="limit">The page size.</param>
    /// <returns>The entries.</returns>
    public IAsyncEnumerable<PackageEndpoint> ListAllEndpointsAsync(string apiPackageId, int? limit = null)
    {
        Seg(apiPackageId, nameof(apiPackageId));
        return All((l, a, ct) => ListEndpointsAsync(apiPackageId, l, a, ct), limit);
    }

    /// <summary>
    /// Adds one endpoint of an application (or, with <paramref name="endpointId"/> omitted, every endpoint of
    /// it) in one environment to a package. The answer's warnings list client assignments that now derive no grant.
    /// </summary>
    /// <param name="apiPackageId">The package.</param>
    /// <param name="applicationId">The application.</param>
    /// <param name="environmentId">The environment.</param>
    /// <param name="endpointId">One endpoint, or <c>null</c> for all of them.</param>
    /// <param name="idempotencyKey">The Idempotency-Key to send.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The new entry and warnings.</returns>
    public async Task<PackageEndpointAdded> AddEndpointAsync(
        string apiPackageId, string applicationId, string environmentId, string? endpointId = null, string? idempotencyKey = null, CancellationToken cancellationToken = default)
    {
        var path = $"/api_packages/{Seg(apiPackageId, nameof(apiPackageId))}/endpoints";
        var body = Compact(("application_id", applicationId), ("environment_id", environmentId), ("endpoint_id", endpointId));
        var payload = await Transport.SendAsync(HttpMethod.Post, path, null, body, idempotencyKey, cancellationToken).ConfigureAwait(false);
        var data = Data(payload, HttpMethod.Post, path) as JsonObject ?? throw Invalid(HttpMethod.Post, path);
        var warnings = (payload as JsonObject)?["warnings"] is JsonArray w ? w.OfType<JsonObject>().Select(x => new ApiWarning(x)).ToArray() : Array.Empty<ApiWarning>();
        return new PackageEndpointAdded(new PackageEndpoint(data), warnings);
    }

    /// <summary>Removes a package entry (its id from <see cref="ListEndpointsAsync"/>).</summary>
    /// <param name="apiPackageId">The package.</param>
    /// <param name="accessId">The entry's id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The deletion, with warnings.</returns>
    public Task<Deleted> RemoveEndpointAsync(string apiPackageId, string accessId, CancellationToken cancellationToken = default) =>
        DeletedAsync($"/api_packages/{Seg(apiPackageId, nameof(apiPackageId))}/endpoints/{Seg(accessId, nameof(accessId))}", cancellationToken);
}

/// <summary><c>GET /endpoints</c>: the endpoints of your applications.</summary>
public sealed class EndpointsResource : ManagementResource
{
    internal EndpointsResource(ManagementTransport transport) : base(transport, string.Empty)
    {
    }

    /// <summary>One page of endpoints, optionally of one application and/or one deployed version name.</summary>
    /// <param name="applicationId">Only this application's.</param>
    /// <param name="version">Only this deployed version's.</param>
    /// <param name="limit">1 to 100.</param>
    /// <param name="after">The previous page's cursor.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The page.</returns>
    public Task<Page<ApplicationEndpoint>> ListAsync(
        string? applicationId = null, string? version = null, int? limit = null, string? after = null, CancellationToken cancellationToken = default) =>
        PageAsync(o => new ApplicationEndpoint(o), "/endpoints", limit, after, cancellationToken, new KeyValuePair<string, string?>("application_id", applicationId), new KeyValuePair<string, string?>("version", version));

    /// <summary>Every endpoint matching the filters.</summary>
    /// <param name="applicationId">Only this application's.</param>
    /// <param name="version">Only this deployed version's.</param>
    /// <param name="limit">The page size.</param>
    /// <returns>The endpoints.</returns>
    public IAsyncEnumerable<ApplicationEndpoint> ListAllAsync(string? applicationId = null, string? version = null, int? limit = null) =>
        All((l, a, ct) => ListAsync(applicationId, version, l, a, ct), limit);
}

/// <summary><c>/clients</c>: client invites, managed clients, their package assignments and direct grants.</summary>
public sealed class ClientsResource : ManagementResource
{
    internal ClientsResource(ManagementTransport transport) : base(transport, string.Empty)
    {
    }

    /// <summary>One page of clients (client invites, pending and accepted).</summary>
    /// <param name="limit">1 to 100.</param>
    /// <param name="after">The previous page's cursor.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The page.</returns>
    public Task<Page<Client>> ListAsync(int? limit = null, string? after = null, CancellationToken cancellationToken = default) =>
        PageAsync(o => new Client(o), "/clients", limit, after, cancellationToken);

    /// <summary>Every client.</summary>
    /// <param name="limit">The page size.</param>
    /// <returns>The clients.</returns>
    public IAsyncEnumerable<Client> ListAllAsync(int? limit = null) => All((l, a, ct) => ListAsync(l, a, ct), limit);

    /// <summary>A client, with its contacts and pre-assignments.</summary>
    /// <param name="clientId">The id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The client.</returns>
    public async Task<Client> GetAsync(string clientId, CancellationToken cancellationToken = default) =>
        new(await CallAsync(HttpMethod.Get, "/clients/" + Seg(clientId, nameof(clientId)), null, null, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Invites a client (<c>POST /clients</c>): the key's organization is the target (the provider) and the
    /// client it invites is the source. Share the returned <see cref="Client.InviteCode"/> with it.
    /// </summary>
    /// <param name="name">The client's name.</param>
    /// <param name="contacts">Your contacts to share with the client.</param>
    /// <param name="packages">Packages to assign when it accepts.</param>
    /// <param name="grants">Grants to make when it accepts.</param>
    /// <param name="managed"><c>true</c> creates a managed client instead (no packages or grants).</param>
    /// <param name="ownerEmail">With <paramref name="managed"/>, the person at your customer who will own it.</param>
    /// <param name="idempotencyKey">The Idempotency-Key to send.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The client.</returns>
    public async Task<Client> CreateAsync(
        string name,
        IEnumerable<ContactInput>? contacts = null,
        IEnumerable<PackageInput>? packages = null,
        IEnumerable<GrantInput>? grants = null,
        bool? managed = null,
        string? ownerEmail = null,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        var body = Compact(
            ("name", name),
            ("contacts", contacts is null ? null : new JsonArray(contacts.Select(c => (JsonNode?)c.ToJson()).ToArray())),
            ("packages", packages is null ? null : new JsonArray(packages.Select(p => (JsonNode?)p.ToJson()).ToArray())),
            ("grants", grants is null ? null : new JsonArray(grants.Select(g => (JsonNode?)g.ToJson()).ToArray())),
            ("managed", managed is null ? null : JsonValue.Create(managed.Value)),
            ("owner_email", ownerEmail));
        return new Client(await CallAsync(HttpMethod.Post, "/clients", body, idempotencyKey, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Creates a managed client (<c>POST /clients</c> with <c>managed: true</c>): its organization is created now
    /// and run by you until your customer claims it.
    /// </summary>
    /// <param name="name">The client's name.</param>
    /// <param name="contacts">Your contacts to share.</param>
    /// <param name="ownerEmail">The person at your customer who will own it; change it with <see cref="UpdateAsync"/>.</param>
    /// <param name="idempotencyKey">The Idempotency-Key to send.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The client.</returns>
    public Task<Client> CreateManagedAsync(
        string name, IEnumerable<ContactInput>? contacts = null, string? ownerEmail = null, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        CreateAsync(name, contacts, managed: true, ownerEmail: ownerEmail, idempotencyKey: idempotencyKey, cancellationToken: cancellationToken);

    /// <summary>Updates a client (<c>PATCH /clients/:id</c>). Not retried after a 5xx or a lost connection.</summary>
    /// <param name="clientId">The id.</param>
    /// <param name="ownerEmail">The person at your customer who will own a managed client.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The client.</returns>
    public async Task<Client> UpdateAsync(string clientId, string? ownerEmail = null, CancellationToken cancellationToken = default) =>
        new(await CallAsync(HttpMethod.Patch, "/clients/" + Seg(clientId, nameof(clientId)), Compact(("owner_email", ownerEmail)), null, cancellationToken).ConfigureAwait(false));

    /// <summary>Removes a client. A managed client that still holds credentials is refused with <c>managed_client_has_credentials</c>.</summary>
    /// <param name="clientId">The id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The deletion.</returns>
    public Task<Deleted> DeleteAsync(string clientId, CancellationToken cancellationToken = default) =>
        DeletedAsync("/clients/" + Seg(clientId, nameof(clientId)), cancellationToken);

    /// <summary>
    /// Emails your customer an invite to claim a managed client. <paramref name="returnTo"/>, when given, must
    /// equal a claim return URL your organization registered (else 422 <c>return_to_not_registered</c>); it is
    /// left out of the request when not given.
    /// </summary>
    /// <param name="clientId">The managed client.</param>
    /// <param name="email">Where to send it.</param>
    /// <param name="returnTo">Where to send the customer's browser once they claim it.</param>
    /// <param name="idempotencyKey">The Idempotency-Key to send.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The invite.</returns>
    public async Task<ClaimInvite> SendClaimInviteAsync(
        string clientId, string email, string? returnTo = null, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        new(await CallAsync(
            HttpMethod.Post,
            $"/clients/{Seg(clientId, nameof(clientId))}/claim_invites",
            Compact(("email", email), ("return_to", returnTo)),
            idempotencyKey,
            cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Mints a single-use link that signs a managed client's owner in to its EndPointBlank portal
    /// (<c>POST /clients/:id/portal_sessions</c>). It expires 60 seconds after it is minted: mint it when the
    /// user clicks and redirect their browser to it. The answer is never replayed, so a reused key raises
    /// <see cref="IdempotencyReplayUnavailableException"/>; leave <paramref name="idempotencyKey"/> unset.
    /// </summary>
    /// <param name="clientId">The managed client.</param>
    /// <param name="returnUrl">A registered claim return URL the portal links back to; without it the request has no body.</param>
    /// <param name="idempotencyKey">The Idempotency-Key to send; a new one by default.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The session.</returns>
    public async Task<PortalSession> CreatePortalSessionAsync(
        string clientId, string? returnUrl = null, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        new(await CallAsync(
            HttpMethod.Post,
            $"/clients/{Seg(clientId, nameof(clientId))}/portal_sessions",
            returnUrl is null ? null : new JsonObject { ["return_url"] = returnUrl },
            idempotencyKey,
            cancellationToken).ConfigureAwait(false));

    /// <summary>One page of a client's package assignments.</summary>
    /// <param name="clientId">The client.</param>
    /// <param name="limit">1 to 100.</param>
    /// <param name="after">The previous page's cursor.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The page.</returns>
    public Task<Page<PackageAssignment>> ListPackagesAsync(string clientId, int? limit = null, string? after = null, CancellationToken cancellationToken = default) =>
        PageAsync(o => new PackageAssignment(o), $"/clients/{Seg(clientId, nameof(clientId))}/packages", limit, after, cancellationToken);

    /// <summary>Every package assignment of a client.</summary>
    /// <param name="clientId">The client.</param>
    /// <param name="limit">The page size.</param>
    /// <returns>The assignments.</returns>
    public IAsyncEnumerable<PackageAssignment> ListAllPackagesAsync(string clientId, int? limit = null)
    {
        Seg(clientId, nameof(clientId));
        return All((l, a, ct) => ListPackagesAsync(clientId, l, a, ct), limit);
    }

    /// <summary>Assigns an API package to a client in one of your environments (<c>pending</c> until it accepts).</summary>
    /// <param name="clientId">The client.</param>
    /// <param name="apiPackageId">The package.</param>
    /// <param name="environmentId">The environment.</param>
    /// <param name="idempotencyKey">The Idempotency-Key to send.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The assignment.</returns>
    public async Task<PackageAssignment> AssignPackageAsync(
        string clientId, string apiPackageId, string environmentId, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        new(await CallAsync(
            HttpMethod.Post,
            $"/clients/{Seg(clientId, nameof(clientId))}/packages",
            new JsonObject { ["api_package_id"] = apiPackageId, ["environment_id"] = environmentId },
            idempotencyKey,
            cancellationToken).ConfigureAwait(false));

    /// <summary>Moves an assignment to another environment. Not retried after a 5xx or a lost connection.</summary>
    /// <param name="clientId">The client.</param>
    /// <param name="assignmentId">The assignment.</param>
    /// <param name="environmentId">The new environment.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The assignment.</returns>
    public async Task<PackageAssignment> UpdatePackageAsync(string clientId, string assignmentId, string environmentId, CancellationToken cancellationToken = default) =>
        new(await CallAsync(
            HttpMethod.Patch,
            $"/clients/{Seg(clientId, nameof(clientId))}/packages/{Seg(assignmentId, nameof(assignmentId))}",
            new JsonObject { ["environment_id"] = environmentId },
            null,
            cancellationToken).ConfigureAwait(false));

    /// <summary>Removes a package assignment.</summary>
    /// <param name="clientId">The client.</param>
    /// <param name="assignmentId">The assignment.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The deletion.</returns>
    public Task<Deleted> UnassignPackageAsync(string clientId, string assignmentId, CancellationToken cancellationToken = default) =>
        DeletedAsync($"/clients/{Seg(clientId, nameof(clientId))}/packages/{Seg(assignmentId, nameof(assignmentId))}", cancellationToken);

    /// <summary>One page of a client's direct grants.</summary>
    /// <param name="clientId">The client.</param>
    /// <param name="limit">1 to 100.</param>
    /// <param name="after">The previous page's cursor.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The page.</returns>
    public Task<Page<Grant>> ListGrantsAsync(string clientId, int? limit = null, string? after = null, CancellationToken cancellationToken = default) =>
        PageAsync(o => new Grant(o), $"/clients/{Seg(clientId, nameof(clientId))}/grants", limit, after, cancellationToken);

    /// <summary>Every direct grant of a client.</summary>
    /// <param name="clientId">The client.</param>
    /// <param name="limit">The page size.</param>
    /// <returns>The grants.</returns>
    public IAsyncEnumerable<Grant> ListAllGrantsAsync(string clientId, int? limit = null)
    {
        Seg(clientId, nameof(clientId));
        return All((l, a, ct) => ListGrantsAsync(clientId, l, a, ct), limit);
    }

    /// <summary>
    /// Grants the client (the source) access to one of your applications (the target), or one endpoint of
    /// it, in one environment.
    /// </summary>
    /// <param name="clientId">The client.</param>
    /// <param name="targetApplicationId">The target application.</param>
    /// <param name="environmentId">The environment.</param>
    /// <param name="targetEndpointId">One endpoint, or <c>null</c> for every endpoint.</param>
    /// <param name="idempotencyKey">The Idempotency-Key to send.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The grant.</returns>
    public async Task<Grant> CreateGrantAsync(
        string clientId, string targetApplicationId, string environmentId, string? targetEndpointId = null, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        new(await CallAsync(
            HttpMethod.Post,
            $"/clients/{Seg(clientId, nameof(clientId))}/grants",
            Compact(("target_application_id", targetApplicationId), ("environment_id", environmentId), ("target_endpoint_id", targetEndpointId)),
            idempotencyKey,
            cancellationToken).ConfigureAwait(false));

    /// <summary>Revokes a direct grant; <see cref="Deleted.StillGrantedByPackage"/> says whether a package keeps it granted.</summary>
    /// <param name="clientId">The client.</param>
    /// <param name="grantId">The grant.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The deletion.</returns>
    public Task<Deleted> DeleteGrantAsync(string clientId, string grantId, CancellationToken cancellationToken = default) =>
        DeletedAsync($"/clients/{Seg(clientId, nameof(clientId))}/grants/{Seg(grantId, nameof(grantId))}", cancellationToken);
}

/// <summary><c>/applications</c> of the key's organization, or of a managed client.</summary>
public sealed class ApplicationsResource : ManagementResource
{
    internal ApplicationsResource(ManagementTransport transport, string prefix) : base(transport, prefix)
    {
    }

    /// <summary>One page of applications.</summary>
    /// <param name="limit">1 to 100.</param>
    /// <param name="after">The previous page's cursor.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The page.</returns>
    public Task<Page<Application>> ListAsync(int? limit = null, string? after = null, CancellationToken cancellationToken = default) =>
        PageAsync(o => new Application(o), "/applications", limit, after, cancellationToken);

    /// <summary>Every application.</summary>
    /// <param name="limit">The page size.</param>
    /// <returns>The applications.</returns>
    public IAsyncEnumerable<Application> ListAllAsync(int? limit = null) => All((l, a, ct) => ListAsync(l, a, ct), limit);

    /// <summary>One application.</summary>
    /// <param name="applicationId">The id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The application.</returns>
    public async Task<Application> GetAsync(string applicationId, CancellationToken cancellationToken = default) =>
        new(await CallAsync(HttpMethod.Get, "/applications/" + Seg(applicationId, nameof(applicationId)), null, null, cancellationToken).ConfigureAwait(false));

    /// <summary>Creates an application, placed in each environment given a base URL (at least one).</summary>
    /// <param name="name">The name.</param>
    /// <param name="environmentBaseUrls">Environment id to base URL.</param>
    /// <param name="public">Whether it is public.</param>
    /// <param name="organizationGroupId">Its organization group.</param>
    /// <param name="idempotencyKey">The Idempotency-Key to send.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The application.</returns>
    public async Task<Application> CreateAsync(
        string name,
        IReadOnlyDictionary<string, string> environmentBaseUrls,
        bool? @public = null,
        string? organizationGroupId = null,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(environmentBaseUrls);
        var urls = new JsonObject();
        foreach (var (environmentId, url) in environmentBaseUrls)
        {
            urls[environmentId] = url;
        }

        var body = Compact(
            ("name", name),
            ("environment_base_urls", urls),
            ("public", @public is null ? null : JsonValue.Create(@public.Value)),
            ("organization_group_id", organizationGroupId));
        return new Application(await CallAsync(HttpMethod.Post, "/applications", body, idempotencyKey, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Renames an application or changes whether it is public. Not retried after a 5xx or a lost connection.</summary>
    /// <param name="applicationId">The id.</param>
    /// <param name="name">A new name.</param>
    /// <param name="public">Whether it is public.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The application.</returns>
    public async Task<Application> UpdateAsync(string applicationId, string? name = null, bool? @public = null, CancellationToken cancellationToken = default) =>
        new(await CallAsync(
            HttpMethod.Patch,
            "/applications/" + Seg(applicationId, nameof(applicationId)),
            Compact(("name", name), ("public", @public is null ? null : JsonValue.Create(@public.Value))),
            null,
            cancellationToken).ConfigureAwait(false));

    /// <summary>Deletes an application; refused with <c>has_dependents</c> while grants or credentials depend on it.</summary>
    /// <param name="applicationId">The id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The deletion.</returns>
    public Task<Deleted> DeleteAsync(string applicationId, CancellationToken cancellationToken = default) =>
        DeletedAsync("/applications/" + Seg(applicationId, nameof(applicationId)), cancellationToken);

    /// <summary>One page of an application's environments.</summary>
    /// <param name="applicationId">The application.</param>
    /// <param name="limit">1 to 100.</param>
    /// <param name="after">The previous page's cursor.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The page.</returns>
    public Task<Page<ApplicationEnvironment>> ListEnvironmentsAsync(string applicationId, int? limit = null, string? after = null, CancellationToken cancellationToken = default) =>
        PageAsync(o => new ApplicationEnvironment(o), $"/applications/{Seg(applicationId, nameof(applicationId))}/environments", limit, after, cancellationToken);

    /// <summary>Every environment of an application.</summary>
    /// <param name="applicationId">The application.</param>
    /// <param name="limit">The page size.</param>
    /// <returns>The application environments.</returns>
    public IAsyncEnumerable<ApplicationEnvironment> ListAllEnvironmentsAsync(string applicationId, int? limit = null)
    {
        Seg(applicationId, nameof(applicationId));
        return All((l, a, ct) => ListEnvironmentsAsync(applicationId, l, a, ct), limit);
    }

    /// <summary>Places an application in an environment at a base URL.</summary>
    /// <param name="applicationId">The application.</param>
    /// <param name="environmentId">The environment.</param>
    /// <param name="baseUrl">The base URL.</param>
    /// <param name="idempotencyKey">The Idempotency-Key to send.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The application environment.</returns>
    public async Task<ApplicationEnvironment> AddEnvironmentAsync(
        string applicationId, string environmentId, string baseUrl, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        new(await CallAsync(
            HttpMethod.Post,
            $"/applications/{Seg(applicationId, nameof(applicationId))}/environments",
            new JsonObject { ["environment_id"] = environmentId, ["base_url"] = baseUrl },
            idempotencyKey,
            cancellationToken).ConfigureAwait(false));

    /// <summary>Removes an application from an environment.</summary>
    /// <param name="applicationId">The application.</param>
    /// <param name="applicationEnvironmentId">The application environment.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The deletion.</returns>
    public Task<Deleted> RemoveEnvironmentAsync(string applicationId, string applicationEnvironmentId, CancellationToken cancellationToken = default) =>
        DeletedAsync(
            $"/applications/{Seg(applicationId, nameof(applicationId))}/environments/{Seg(applicationEnvironmentId, nameof(applicationEnvironmentId))}",
            cancellationToken);
}

/// <summary><c>/environments</c> of the key's organization, or of a managed client.</summary>
public sealed class EnvironmentsResource : ManagementResource
{
    internal EnvironmentsResource(ManagementTransport transport, string prefix) : base(transport, prefix)
    {
    }

    /// <summary>One page of environments.</summary>
    /// <param name="limit">1 to 100.</param>
    /// <param name="after">The previous page's cursor.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The page.</returns>
    public Task<Page<OrganizationEnvironment>> ListAsync(int? limit = null, string? after = null, CancellationToken cancellationToken = default) =>
        PageAsync(o => new OrganizationEnvironment(o), "/environments", limit, after, cancellationToken);

    /// <summary>Every environment.</summary>
    /// <param name="limit">The page size.</param>
    /// <returns>The environments.</returns>
    public IAsyncEnumerable<OrganizationEnvironment> ListAllAsync(int? limit = null) => All((l, a, ct) => ListAsync(l, a, ct), limit);

    /// <summary>One environment.</summary>
    /// <param name="environmentId">The id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The environment.</returns>
    public async Task<OrganizationEnvironment> GetAsync(string environmentId, CancellationToken cancellationToken = default) =>
        new(await CallAsync(HttpMethod.Get, "/environments/" + Seg(environmentId, nameof(environmentId)), null, null, cancellationToken).ConfigureAwait(false));

    /// <summary>Creates an environment.</summary>
    /// <param name="name">The name.</param>
    /// <param name="domain">The domain.</param>
    /// <param name="isDefault">Whether it is the default.</param>
    /// <param name="idempotencyKey">The Idempotency-Key to send.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The environment.</returns>
    public async Task<OrganizationEnvironment> CreateAsync(
        string name, string domain, bool? isDefault = null, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        new(await CallAsync(
            HttpMethod.Post,
            "/environments",
            Compact(("name", name), ("domain", domain), ("is_default", isDefault is null ? null : JsonValue.Create(isDefault.Value))),
            idempotencyKey,
            cancellationToken).ConfigureAwait(false));

    /// <summary>Changes an environment. Not retried after a 5xx or a lost connection; production is refused with <c>protected</c>.</summary>
    /// <param name="environmentId">The id.</param>
    /// <param name="name">A new name.</param>
    /// <param name="domain">A new domain.</param>
    /// <param name="isDefault">Whether it is the default.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The environment.</returns>
    public async Task<OrganizationEnvironment> UpdateAsync(
        string environmentId, string? name = null, string? domain = null, bool? isDefault = null, CancellationToken cancellationToken = default) =>
        new(await CallAsync(
            HttpMethod.Patch,
            "/environments/" + Seg(environmentId, nameof(environmentId)),
            Compact(("name", name), ("domain", domain), ("is_default", isDefault is null ? null : JsonValue.Create(isDefault.Value))),
            null,
            cancellationToken).ConfigureAwait(false));

    /// <summary>Deletes an environment.</summary>
    /// <param name="environmentId">The id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The deletion.</returns>
    public Task<Deleted> DeleteAsync(string environmentId, CancellationToken cancellationToken = default) =>
        DeletedAsync("/environments/" + Seg(environmentId, nameof(environmentId)), cancellationToken);
}

/// <summary><c>/credentials</c>: runtime credentials of the key's organization, or of a managed client.</summary>
public sealed class CredentialsResource : ManagementResource
{
    internal CredentialsResource(ManagementTransport transport, string prefix) : base(transport, prefix)
    {
    }

    /// <summary>One page of credentials: metadata only, never a secret.</summary>
    /// <param name="applicationEnvironmentId">Only this application environment's.</param>
    /// <param name="limit">1 to 100.</param>
    /// <param name="after">The previous page's cursor.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The page.</returns>
    public Task<Page<Credential>> ListAsync(string? applicationEnvironmentId = null, int? limit = null, string? after = null, CancellationToken cancellationToken = default) =>
        PageAsync(o => new Credential(o), "/credentials", limit, after, cancellationToken, new KeyValuePair<string, string?>("application_environment_id", applicationEnvironmentId));

    /// <summary>Every credential.</summary>
    /// <param name="applicationEnvironmentId">Only this application environment's.</param>
    /// <param name="limit">The page size.</param>
    /// <returns>The credentials.</returns>
    public IAsyncEnumerable<Credential> ListAllAsync(string? applicationEnvironmentId = null, int? limit = null) =>
        All((l, a, ct) => ListAsync(applicationEnvironmentId, l, a, ct), limit);

    /// <summary>A credential's metadata; <see cref="Credential.ClientSecret"/> is <c>null</c>.</summary>
    /// <param name="credentialId">The id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The credential.</returns>
    public async Task<Credential> GetAsync(string credentialId, CancellationToken cancellationToken = default) =>
        new(await CallAsync(HttpMethod.Get, "/credentials/" + Seg(credentialId, nameof(credentialId)), null, null, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Issues a runtime credential for an application environment. The secret is returned this once; a
    /// retry of a request that already succeeded raises <see cref="IdempotencyReplayUnavailableException"/>.
    /// </summary>
    /// <param name="applicationEnvironmentId">The application environment.</param>
    /// <param name="idempotencyKey">The Idempotency-Key to send.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The credential, with its secret.</returns>
    public async Task<Credential> CreateAsync(string applicationEnvironmentId, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        new(await CallAsync(
            HttpMethod.Post,
            "/credentials",
            new JsonObject { ["application_environment_id"] = applicationEnvironmentId },
            idempotencyKey,
            cancellationToken).ConfigureAwait(false));

    /// <summary>Issues a new secret (returned once); the old one keeps working for the grace window.</summary>
    /// <param name="credentialId">The id.</param>
    /// <param name="idempotencyKey">The Idempotency-Key to send.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The credential, with its new secret.</returns>
    public async Task<Credential> RotateAsync(string credentialId, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        new(await CallAsync(HttpMethod.Post, $"/credentials/{Seg(credentialId, nameof(credentialId))}/rotate", null, idempotencyKey, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Revokes a credential (removed from intake, then deleted). A retry after a lost answer whose first
    /// attempt took effect raises <see cref="NotFoundException"/>: the credential is gone either way.
    /// </summary>
    /// <param name="credentialId">The id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The deletion.</returns>
    public Task<Deleted> RevokeAsync(string credentialId, CancellationToken cancellationToken = default) =>
        DeletedAsync("/credentials/" + Seg(credentialId, nameof(credentialId)), cancellationToken);
}
