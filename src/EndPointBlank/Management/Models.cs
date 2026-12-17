using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace EndPointBlank.Management;

/// <summary>Reads fields of an answer leniently: a missing or mistyped field is <c>null</c>.</summary>
internal static class J
{
    public static string? Str(JsonObject o, string name) =>
        o.TryGetPropertyValue(name, out var n) && n is JsonValue v
            ? v.TryGetValue<string>(out var s) ? s : v.ToJsonString()
            : null;

    public static bool? Bool(JsonObject o, string name) =>
        o.TryGetPropertyValue(name, out var n) && n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    public static JsonObject? Obj(JsonObject o, string name) =>
        o.TryGetPropertyValue(name, out var n) ? n as JsonObject : null;

    public static IReadOnlyList<T>? List<T>(JsonObject o, string name, Func<JsonObject, T> map) =>
        o.TryGetPropertyValue(name, out var n) && n is JsonArray a ? a.OfType<JsonObject>().Select(map).ToArray() : null;

    public static IReadOnlyList<string> Strings(JsonObject o, string name) =>
        o.TryGetPropertyValue(name, out var n) && n is JsonArray a
            ? a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : v.ToJsonString()).ToArray()
            : Array.Empty<string>();
}

/// <summary>
/// Base of every management API model. <see cref="Raw"/> keeps the object the model was built from, so a
/// field the API adds later is readable before this SDK names it.
/// </summary>
/// <remarks>
/// Secrets (<see cref="Credential.ClientSecret"/>, <see cref="Client.InviteCode"/>, <see cref="PortalSession.Url"/>)
/// are readable only from their own properties, which JSON serialization skips: <see cref="Raw"/> leaves them out, so
/// serializing or destructure-logging a model never writes a secret.
/// </remarks>
public abstract class ManagementModel
{
    /// <summary>Keys that hold a bearer secret wherever they appear.</summary>
    private static readonly string[] SecretKeys = { "client_secret", "invite_code" };

    private readonly JsonObject _raw;

    private protected ManagementModel(JsonObject raw)
    {
        _raw = raw;
    }

    /// <summary>
    /// A copy of the JSON object this model was read from, without its secrets (<c>client_secret</c> and
    /// <c>invite_code</c> at any depth, and a portal session's <c>url</c>). Changing it changes nothing.
    /// </summary>
    public JsonObject Raw
    {
        get
        {
            var copy = (JsonObject)_raw.DeepClone();
            Redact(copy);
            foreach (var key in TopLevelSecretKeys)
            {
                copy.Remove(key);
            }

            return copy;
        }
    }

    /// <summary>Keys of this model's own object that hold a bearer secret, besides <see cref="SecretKeys"/>.</summary>
    private protected virtual IEnumerable<string> TopLevelSecretKeys => Array.Empty<string>();

    private static void Redact(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in SecretKeys)
                {
                    o.Remove(key);
                }

                foreach (var (_, child) in o)
                {
                    Redact(child);
                }

                break;
            case JsonArray a:
                foreach (var child in a)
                {
                    Redact(child);
                }

                break;
        }
    }
}

/// <summary>One page of a list. Enumerating a page enumerates its items.</summary>
/// <typeparam name="T">The item type.</typeparam>
public sealed class Page<T> : IReadOnlyList<T>
{
    /// <summary>Creates a page.</summary>
    /// <param name="items">The items.</param>
    /// <param name="nextCursor">The cursor for the next page, or <c>null</c> on the last page.</param>
    public Page(IReadOnlyList<T> items, string? nextCursor)
    {
        Items = items;
        NextCursor = nextCursor;
    }

    /// <summary>The items.</summary>
    public IReadOnlyList<T> Items { get; }

    /// <summary>Pass as <c>after</c> for the next page; <c>null</c> on the last page.</summary>
    public string? NextCursor { get; }

    /// <summary>Whether another page follows.</summary>
    public bool HasMore => NextCursor is not null;

    /// <inheritdoc />
    public int Count => Items.Count;

    /// <inheritdoc />
    public T this[int index] => Items[index];

    /// <inheritdoc />
    public IEnumerator<T> GetEnumerator() => Items.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>The management key a request was made with: its name and scope only.</summary>
public sealed class KeyInfo : ManagementModel
{
    internal KeyInfo(JsonObject o) : base(o)
    {
        Name = J.Str(o, "name");
        Scope = J.Str(o, "scope");
    }

    /// <summary>The key's name.</summary>
    public string? Name { get; }

    /// <summary><c>read</c> or <c>write</c>.</summary>
    public string? Scope { get; }
}

/// <summary><c>GET /organization</c>: the organization the key belongs to.</summary>
public sealed class Organization : ManagementModel
{
    internal Organization(JsonObject o) : base(o)
    {
        Id = J.Str(o, "id");
        Name = J.Str(o, "name");
        Domain = J.Str(o, "domain");
        Slug = J.Str(o, "slug");
        Key = J.Obj(o, "key") is { } k ? new KeyInfo(k) : null;
    }

    /// <summary>The id.</summary>
    public string? Id { get; }

    /// <summary>The name.</summary>
    public string? Name { get; }

    /// <summary>The domain.</summary>
    public string? Domain { get; }

    /// <summary>The slug.</summary>
    public string? Slug { get; }

    /// <summary>The key the request was made with.</summary>
    public KeyInfo? Key { get; }

    /// <inheritdoc />
    public override string ToString() => $"Organization {{ Id = {Id}, Name = {Name}, Slug = {Slug} }}";
}

/// <summary>A warning beside a 2xx answer, e.g. <c>assignment_derives_nothing</c>.</summary>
public sealed class ApiWarning : ManagementModel
{
    internal ApiWarning(JsonObject o) : base(o)
    {
        Code = J.Str(o, "code");
        Message = J.Str(o, "message");
        ClientOrganizationId = J.Str(o, "client_organization_id");
        EnvironmentId = J.Str(o, "environment_id");
    }

    /// <summary>The warning's code.</summary>
    public string? Code { get; }

    /// <summary>The message.</summary>
    public string? Message { get; }

    /// <summary>The client organization it concerns.</summary>
    public string? ClientOrganizationId { get; }

    /// <summary>The environment it concerns.</summary>
    public string? EnvironmentId { get; }
}

/// <summary>
/// The answer to a <c>DELETE</c>. <see cref="StillGrantedByPackage"/> is set only for a client's direct grant,
/// and <see cref="Warnings"/> only for a package endpoint.
/// </summary>
public sealed class Deleted : ManagementModel
{
    internal Deleted(JsonObject o, JsonNode? warnings) : base(o)
    {
        Id = J.Str(o, "id");
        IsDeleted = J.Bool(o, "deleted") ?? false;
        StillGrantedByPackage = J.Bool(o, "still_granted_by_package");
        Warnings = warnings is JsonArray a ? a.OfType<JsonObject>().Select(w => new ApiWarning(w)).ToArray() : Array.Empty<ApiWarning>();
    }

    /// <summary>The deleted resource's id.</summary>
    public string? Id { get; }

    /// <summary><c>deleted: true</c>.</summary>
    public bool IsDeleted { get; }

    /// <summary>Whether a package the client holds still grants what a deleted direct grant granted.</summary>
    public bool? StillGrantedByPackage { get; }

    /// <summary>Warnings beside the answer.</summary>
    public IReadOnlyList<ApiWarning> Warnings { get; }

    /// <inheritdoc />
    public override string ToString() => $"Deleted {{ Id = {Id}, IsDeleted = {IsDeleted} }}";
}

/// <summary>An API package.</summary>
public sealed class ApiPackage : ManagementModel
{
    internal ApiPackage(JsonObject o) : base(o)
    {
        Id = J.Str(o, "id");
        Name = J.Str(o, "name");
        OrganizationId = J.Str(o, "organization_id");
        InsertedAt = J.Str(o, "inserted_at");
        UpdatedAt = J.Str(o, "updated_at");
    }

    /// <summary>The id.</summary>
    public string? Id { get; }

    /// <summary>The name.</summary>
    public string? Name { get; }

    /// <summary>The owning organization.</summary>
    public string? OrganizationId { get; }

    /// <summary>When it was created (ISO 8601).</summary>
    public string? InsertedAt { get; }

    /// <summary>When it was last changed (ISO 8601).</summary>
    public string? UpdatedAt { get; }

    /// <inheritdoc />
    public override string ToString() => $"ApiPackage {{ Id = {Id}, Name = {Name} }}";
}

/// <summary>The endpoint a package entry names.</summary>
public sealed class EndpointRef : ManagementModel
{
    internal EndpointRef(JsonObject o) : base(o)
    {
        Id = J.Str(o, "id");
        Path = J.Str(o, "path");
        Action = J.Str(o, "action");
    }

    /// <summary>The id.</summary>
    public string? Id { get; }

    /// <summary>The path.</summary>
    public string? Path { get; }

    /// <summary>The HTTP method.</summary>
    public string? Action { get; }
}

/// <summary>
/// One entry of what an API package publishes: an endpoint of an application (or, with
/// <see cref="AllEndpoints"/>, every endpoint of it) in one environment. Its <see cref="Id"/> is the access id that removes it.
/// </summary>
public sealed class PackageEndpoint : ManagementModel
{
    internal PackageEndpoint(JsonObject o) : base(o)
    {
        Id = J.Str(o, "id");
        ApiPackageId = J.Str(o, "api_package_id");
        ApplicationId = J.Str(o, "application_id");
        EndpointId = J.Str(o, "endpoint_id");
        AllEndpoints = J.Bool(o, "all_endpoints") ?? false;
        Endpoint = J.Obj(o, "endpoint") is { } e ? new EndpointRef(e) : null;
        EnvironmentId = J.Str(o, "environment_id");
        InsertedAt = J.Str(o, "inserted_at");
    }

    /// <summary>The access id.</summary>
    public string? Id { get; }

    /// <summary>The package.</summary>
    public string? ApiPackageId { get; }

    /// <summary>The application.</summary>
    public string? ApplicationId { get; }

    /// <summary>The endpoint, unless <see cref="AllEndpoints"/>.</summary>
    public string? EndpointId { get; }

    /// <summary>Whether every endpoint of the application is published.</summary>
    public bool AllEndpoints { get; }

    /// <summary>The endpoint's path and method.</summary>
    public EndpointRef? Endpoint { get; }

    /// <summary>The environment.</summary>
    public string? EnvironmentId { get; }

    /// <summary>When it was added.</summary>
    public string? InsertedAt { get; }

    /// <inheritdoc />
    public override string ToString() => $"PackageEndpoint {{ Id = {Id}, ApplicationId = {ApplicationId}, AllEndpoints = {AllEndpoints} }}";
}

/// <summary>The answer to adding an endpoint to a package: the new entry, and the client assignments that now derive no grant.</summary>
public sealed class PackageEndpointAdded
{
    internal PackageEndpointAdded(PackageEndpoint endpoint, IReadOnlyList<ApiWarning> warnings)
    {
        Endpoint = endpoint;
        Warnings = warnings;
    }

    /// <summary>The new entry.</summary>
    public PackageEndpoint Endpoint { get; }

    /// <summary>The warnings.</summary>
    public IReadOnlyList<ApiWarning> Warnings { get; }
}

/// <summary>An endpoint of one of the organization's applications (<c>GET /endpoints</c>).</summary>
public sealed class ApplicationEndpoint : ManagementModel
{
    internal ApplicationEndpoint(JsonObject o) : base(o)
    {
        Id = J.Str(o, "id");
        ApplicationId = J.Str(o, "application_id");
        Path = J.Str(o, "path");
        Action = J.Str(o, "action");
        Public = J.Bool(o, "public");
        InsertedAt = J.Str(o, "inserted_at");
        UpdatedAt = J.Str(o, "updated_at");
    }

    /// <summary>The id.</summary>
    public string? Id { get; }

    /// <summary>The application.</summary>
    public string? ApplicationId { get; }

    /// <summary>The route pattern.</summary>
    public string? Path { get; }

    /// <summary>The HTTP method.</summary>
    public string? Action { get; }

    /// <summary>Whether it is public.</summary>
    public bool? Public { get; }

    /// <summary>When it was created.</summary>
    public string? InsertedAt { get; }

    /// <summary>When it was last changed.</summary>
    public string? UpdatedAt { get; }

    /// <inheritdoc />
    public override string ToString() => $"ApplicationEndpoint {{ Id = {Id}, Action = {Action}, Path = {Path} }}";
}

/// <summary>A contact shared with a client.</summary>
public sealed class Contact : ManagementModel
{
    internal Contact(JsonObject o) : base(o)
    {
        Id = J.Str(o, "id");
        Email = J.Str(o, "email");
        FirstName = J.Str(o, "first_name");
        LastName = J.Str(o, "last_name");
        Title = J.Str(o, "title");
        PhoneNumber = J.Str(o, "phone_number");
    }

    /// <summary>The id.</summary>
    public string? Id { get; }

    /// <summary>The email address.</summary>
    public string? Email { get; }

    /// <summary>The first name.</summary>
    public string? FirstName { get; }

    /// <summary>The last name.</summary>
    public string? LastName { get; }

    /// <summary>The title.</summary>
    public string? Title { get; }

    /// <summary>The phone number.</summary>
    public string? PhoneNumber { get; }
}

/// <summary>An organization named by id and name.</summary>
public sealed class OrganizationRef : ManagementModel
{
    internal OrganizationRef(JsonObject o) : base(o)
    {
        Id = J.Str(o, "id");
        Name = J.Str(o, "name");
    }

    /// <summary>The id.</summary>
    public string? Id { get; }

    /// <summary>The name.</summary>
    public string? Name { get; }
}

/// <summary>Why a pre-assigned package or grant could not be applied when the client accepted.</summary>
public sealed class Refusal : ManagementModel
{
    internal Refusal(JsonObject o) : base(o)
    {
        Code = J.Str(o, "code");
        Message = J.Str(o, "message");
        At = J.Str(o, "at");
    }

    /// <summary>The code.</summary>
    public string? Code { get; }

    /// <summary>The message.</summary>
    public string? Message { get; }

    /// <summary>When it was refused.</summary>
    public string? At { get; }
}

/// <summary>
/// An API package a client holds (<c>active</c>), one set up for a client that has not accepted yet
/// (<c>pending</c>), or one that could not be applied when it did (<c>refused</c>; see <see cref="Refusal"/>).
/// </summary>
public sealed class PackageAssignment : ManagementModel
{
    internal PackageAssignment(JsonObject o) : base(o)
    {
        Id = J.Str(o, "id");
        ApiPackageId = J.Str(o, "api_package_id");
        ApiPackageName = J.Str(o, "api_package_name");
        EnvironmentId = J.Str(o, "environment_id");
        Status = J.Str(o, "status");
        Refusal = J.Obj(o, "refusal") is { } r ? new Refusal(r) : null;
        InsertedAt = J.Str(o, "inserted_at");
        UpdatedAt = J.Str(o, "updated_at");
    }

    /// <summary>The assignment id.</summary>
    public string? Id { get; }

    /// <summary>The package.</summary>
    public string? ApiPackageId { get; }

    /// <summary>The package's name.</summary>
    public string? ApiPackageName { get; }

    /// <summary>The environment.</summary>
    public string? EnvironmentId { get; }

    /// <summary><c>active</c>, <c>pending</c> or <c>refused</c>.</summary>
    public string? Status { get; }

    /// <summary>Why it was refused.</summary>
    public Refusal? Refusal { get; }

    /// <summary>When it was created.</summary>
    public string? InsertedAt { get; }

    /// <summary>When it was last changed.</summary>
    public string? UpdatedAt { get; }

    /// <inheritdoc />
    public override string ToString() => $"PackageAssignment {{ Id = {Id}, ApiPackageId = {ApiPackageId}, Status = {Status} }}";
}

/// <summary>
/// A grant a client (the source) holds directly to one of your applications (the target). A <c>null</c>
/// <see cref="TargetEndpointId"/> (<see cref="AllEndpoints"/>) covers every endpoint of it.
/// </summary>
public sealed class Grant : ManagementModel
{
    internal Grant(JsonObject o) : base(o)
    {
        Id = J.Str(o, "id");
        ClientOrganizationId = J.Str(o, "client_organization_id");
        TargetApplicationId = J.Str(o, "target_application_id");
        TargetEndpointId = J.Str(o, "target_endpoint_id");
        AllEndpoints = J.Bool(o, "all_endpoints") ?? false;
        EnvironmentId = J.Str(o, "environment_id");
        AlsoGrantedByApiPackageIds = J.Strings(o, "also_granted_by_api_package_ids");
        SyncedAt = J.Str(o, "synced_at");
        Status = J.Str(o, "status");
        Refusal = J.Obj(o, "refusal") is { } r ? new Refusal(r) : null;
        InsertedAt = J.Str(o, "inserted_at");
        UpdatedAt = J.Str(o, "updated_at");
    }

    /// <summary>The grant id.</summary>
    public string? Id { get; }

    /// <summary>The client (source) organization.</summary>
    public string? ClientOrganizationId { get; }

    /// <summary>The target application.</summary>
    public string? TargetApplicationId { get; }

    /// <summary>The target endpoint, unless every endpoint is granted.</summary>
    public string? TargetEndpointId { get; }

    /// <summary>Whether every endpoint of the target application is granted.</summary>
    public bool AllEndpoints { get; }

    /// <summary>The environment.</summary>
    public string? EnvironmentId { get; }

    /// <summary>Packages the client holds that grant the same access.</summary>
    public IReadOnlyList<string> AlsoGrantedByApiPackageIds { get; }

    /// <summary>When it reached intake.</summary>
    public string? SyncedAt { get; }

    /// <summary><c>active</c>, <c>pending</c> or <c>refused</c>.</summary>
    public string? Status { get; }

    /// <summary>Why it was refused.</summary>
    public Refusal? Refusal { get; }

    /// <summary>When it was created.</summary>
    public string? InsertedAt { get; }

    /// <summary>When it was last changed.</summary>
    public string? UpdatedAt { get; }

    /// <inheritdoc />
    public override string ToString() => $"Grant {{ Id = {Id}, TargetApplicationId = {TargetApplicationId}, Status = {Status} }}";
}

/// <summary>What a client was set up to get before it accepted, and is not an assignment or grant yet.</summary>
public sealed class PreAssignments : ManagementModel
{
    internal PreAssignments(JsonObject o) : base(o)
    {
        Packages = J.List(o, "packages", p => new PackageAssignment(p)) ?? Array.Empty<PackageAssignment>();
        Grants = J.List(o, "grants", g => new Grant(g)) ?? Array.Empty<Grant>();
    }

    /// <summary>Pre-assigned packages.</summary>
    public IReadOnlyList<PackageAssignment> Packages { get; }

    /// <summary>Pre-assigned grants.</summary>
    public IReadOnlyList<Grant> Grants { get; }
}

/// <summary>
/// A client of the key's organization: a client invite, <c>pending</c> or <c>accepted</c>.
/// <see cref="InviteCode"/> is a bearer secret and is left out of <see cref="ToString"/>.
/// </summary>
public sealed class Client : ManagementModel
{
    internal Client(JsonObject o) : base(o)
    {
        Id = J.Str(o, "id");
        Name = J.Str(o, "name");
        Status = J.Str(o, "status");
        AcceptedAt = J.Str(o, "accepted_at");
        Managed = J.Bool(o, "managed") ?? false;
        ClaimedAt = J.Str(o, "claimed_at");
        OwnerEmail = J.Str(o, "owner_email");
        ClientOrganization = J.Obj(o, "client_organization") is { } org ? new OrganizationRef(org) : null;
        InviteCode = J.Str(o, "invite_code");
        Contacts = J.List(o, "contacts", c => new Contact(c));
        PreAssignments = J.Obj(o, "pre_assignments") is { } p ? new PreAssignments(p) : null;
        InsertedAt = J.Str(o, "inserted_at");
        UpdatedAt = J.Str(o, "updated_at");
    }

    /// <summary>The client id.</summary>
    public string? Id { get; }

    /// <summary>The name.</summary>
    public string? Name { get; }

    /// <summary><c>pending</c> or <c>accepted</c>.</summary>
    public string? Status { get; }

    /// <summary>When the client accepted.</summary>
    public string? AcceptedAt { get; }

    /// <summary>Whether this is a managed client you run for your customer until they claim it.</summary>
    public bool Managed { get; }

    /// <summary>When a managed client was claimed.</summary>
    public string? ClaimedAt { get; }

    /// <summary>The person at your customer who will own a managed client.</summary>
    public string? OwnerEmail { get; }

    /// <summary>The client's organization.</summary>
    public OrganizationRef? ClientOrganization { get; }

    /// <summary>The invite code to share with the client, while pending and for a write key. A bearer secret, never serialized.</summary>
    [JsonIgnore]
    public string? InviteCode { get; }

    /// <summary>The contacts (on a single client only).</summary>
    public IReadOnlyList<Contact>? Contacts { get; }

    /// <summary>The pre-assignments (on a single client only).</summary>
    public PreAssignments? PreAssignments { get; }

    /// <summary>When it was created.</summary>
    public string? InsertedAt { get; }

    /// <summary>When it was last changed.</summary>
    public string? UpdatedAt { get; }

    /// <inheritdoc />
    public override string ToString() => $"Client {{ Id = {Id}, Name = {Name}, Status = {Status}, Managed = {Managed} }}";
}

/// <summary>A claim invite sent to a managed client's customer.</summary>
public sealed class ClaimInvite : ManagementModel
{
    internal ClaimInvite(JsonObject o) : base(o)
    {
        ClientId = J.Str(o, "client_id");
        Email = J.Str(o, "email");
        SentAt = J.Str(o, "sent_at");
        ExpiresAt = J.Str(o, "expires_at");
    }

    /// <summary>The managed client.</summary>
    public string? ClientId { get; }

    /// <summary>Where it was sent.</summary>
    public string? Email { get; }

    /// <summary>When it was sent.</summary>
    public string? SentAt { get; }

    /// <summary>When it expires.</summary>
    public string? ExpiresAt { get; }

    /// <inheritdoc />
    public override string ToString() => $"ClaimInvite {{ ClientId = {ClientId}, Email = {Email} }}";
}

/// <summary>
/// A single-use link into a managed client's EndPointBlank portal, for its owner. <see cref="Url"/> is a
/// bearer secret until it expires (60 seconds after it is minted) and is left out of <see cref="ToString"/>.
/// </summary>
public sealed class PortalSession : ManagementModel
{
    internal PortalSession(JsonObject o) : base(o)
    {
        ClientId = J.Str(o, "client_id");
        Url = J.Str(o, "url");
        ExpiresAt = J.Str(o, "expires_at");
        ReturnUrl = J.Str(o, "return_url");
    }

    /// <summary>The managed client.</summary>
    public string? ClientId { get; }

    /// <summary>The link. Redirect the user's browser to it; never render, log or email it. Never serialized.</summary>
    [JsonIgnore]
    public string? Url { get; }

    /// <summary>When the link expires.</summary>
    public string? ExpiresAt { get; }

    /// <summary>The return URL the portal links back to, or <c>null</c>.</summary>
    public string? ReturnUrl { get; }

    /// <inheritdoc />
    private protected override IEnumerable<string> TopLevelSecretKeys => new[] { "url" };

    /// <inheritdoc />
    public override string ToString() => $"PortalSession {{ ClientId = {ClientId}, ExpiresAt = {ExpiresAt}, ReturnUrl = {ReturnUrl} }}";
}

/// <summary>An application.</summary>
public sealed class Application : ManagementModel
{
    internal Application(JsonObject o) : base(o)
    {
        Id = J.Str(o, "id");
        Name = J.Str(o, "name");
        Public = J.Bool(o, "public");
        OrganizationGroupId = J.Str(o, "organization_group_id");
        SyncedAt = J.Str(o, "synced_at");
        InsertedAt = J.Str(o, "inserted_at");
        UpdatedAt = J.Str(o, "updated_at");
    }

    /// <summary>The id.</summary>
    public string? Id { get; }

    /// <summary>The name.</summary>
    public string? Name { get; }

    /// <summary>Whether it is public.</summary>
    public bool? Public { get; }

    /// <summary>Its organization group.</summary>
    public string? OrganizationGroupId { get; }

    /// <summary>When it reached intake.</summary>
    public string? SyncedAt { get; }

    /// <summary>When it was created.</summary>
    public string? InsertedAt { get; }

    /// <summary>When it was last changed.</summary>
    public string? UpdatedAt { get; }

    /// <inheritdoc />
    public override string ToString() => $"Application {{ Id = {Id}, Name = {Name} }}";
}

/// <summary>An environment of the organization. <see cref="Production"/> marks the system-managed one, which cannot be changed or deleted.</summary>
public sealed class OrganizationEnvironment : ManagementModel
{
    internal OrganizationEnvironment(JsonObject o) : base(o)
    {
        Id = J.Str(o, "id");
        Name = J.Str(o, "name");
        Domain = J.Str(o, "domain");
        IsDefault = J.Bool(o, "is_default");
        Production = J.Bool(o, "production");
        SyncedAt = J.Str(o, "synced_at");
        InsertedAt = J.Str(o, "inserted_at");
        UpdatedAt = J.Str(o, "updated_at");
    }

    /// <summary>The id.</summary>
    public string? Id { get; }

    /// <summary>The name.</summary>
    public string? Name { get; }

    /// <summary>The domain.</summary>
    public string? Domain { get; }

    /// <summary>Whether it is the default.</summary>
    public bool? IsDefault { get; }

    /// <summary>Whether it is the system-managed production environment.</summary>
    public bool? Production { get; }

    /// <summary>When it reached intake.</summary>
    public string? SyncedAt { get; }

    /// <summary>When it was created.</summary>
    public string? InsertedAt { get; }

    /// <summary>When it was last changed.</summary>
    public string? UpdatedAt { get; }

    /// <inheritdoc />
    public override string ToString() => $"OrganizationEnvironment {{ Id = {Id}, Name = {Name}, Production = {Production} }}";
}

/// <summary>An application placed in an environment at a base URL.</summary>
public sealed class ApplicationEnvironment : ManagementModel
{
    internal ApplicationEnvironment(JsonObject o) : base(o)
    {
        Id = J.Str(o, "id");
        ApplicationId = J.Str(o, "application_id");
        EnvironmentId = J.Str(o, "environment_id");
        BaseUrl = J.Str(o, "base_url");
        SyncedAt = J.Str(o, "synced_at");
        InsertedAt = J.Str(o, "inserted_at");
        UpdatedAt = J.Str(o, "updated_at");
    }

    /// <summary>The id.</summary>
    public string? Id { get; }

    /// <summary>The application.</summary>
    public string? ApplicationId { get; }

    /// <summary>The environment.</summary>
    public string? EnvironmentId { get; }

    /// <summary>The base URL.</summary>
    public string? BaseUrl { get; }

    /// <summary>When it reached intake.</summary>
    public string? SyncedAt { get; }

    /// <summary>When it was created.</summary>
    public string? InsertedAt { get; }

    /// <summary>When it was last changed.</summary>
    public string? UpdatedAt { get; }

    /// <inheritdoc />
    public override string ToString() => $"ApplicationEnvironment {{ Id = {Id}, BaseUrl = {BaseUrl} }}";
}

/// <summary>The environment a credential belongs to.</summary>
public sealed class CredentialEnvironment : ManagementModel
{
    internal CredentialEnvironment(JsonObject o) : base(o)
    {
        Id = J.Str(o, "id");
        Name = J.Str(o, "name");
    }

    /// <summary>The id.</summary>
    public string? Id { get; }

    /// <summary>The name.</summary>
    public string? Name { get; }
}

/// <summary>The secret a rotation replaced, while it still authenticates.</summary>
public sealed class PreviousSecret : ManagementModel
{
    internal PreviousSecret(JsonObject o) : base(o)
    {
        Last4 = J.Str(o, "last_4");
        ExpiresAt = J.Str(o, "expires_at");
    }

    /// <summary>Its last four characters.</summary>
    public string? Last4 { get; }

    /// <summary>When it stops working.</summary>
    public string? ExpiresAt { get; }
}

/// <summary>
/// A runtime client credential. <see cref="ClientSecret"/> is set only on the answer to a create or a
/// rotate — the one time the API returns it — and is <c>null</c> on every read. It is left out of
/// <see cref="ToString"/>, JSON serialization and <see cref="ManagementModel.Raw"/>, and never logged.
/// </summary>
public sealed class Credential : ManagementModel
{
    internal Credential(JsonObject o) : base(o)
    {
        Id = J.Str(o, "id");
        ClientId = J.Str(o, "client_id");
        SecretLast4 = J.Str(o, "secret_last_4");
        ApplicationEnvironmentId = J.Str(o, "application_environment_id");
        ApplicationId = J.Str(o, "application_id");
        Environment = J.Obj(o, "environment") is { } e ? new CredentialEnvironment(e) : null;
        PreviousSecret = J.Obj(o, "previous_secret") is { } p ? new PreviousSecret(p) : null;
        ExpiredAt = J.Str(o, "expired_at");
        CreatedAt = J.Str(o, "created_at");
        UpdatedAt = J.Str(o, "updated_at");
        ClientSecret = J.Str(o, "client_secret");
    }

    /// <summary>The credential id.</summary>
    public string? Id { get; }

    /// <summary>The runtime client ID.</summary>
    public string? ClientId { get; }

    /// <summary>The secret's last four characters.</summary>
    public string? SecretLast4 { get; }

    /// <summary>The application environment it authenticates.</summary>
    public string? ApplicationEnvironmentId { get; }

    /// <summary>The application.</summary>
    public string? ApplicationId { get; }

    /// <summary>The environment.</summary>
    public CredentialEnvironment? Environment { get; }

    /// <summary>The secret a rotation replaced, while it still works.</summary>
    public PreviousSecret? PreviousSecret { get; }

    /// <summary>When it was revoked or expired.</summary>
    public string? ExpiredAt { get; }

    /// <summary>When it was created.</summary>
    public string? CreatedAt { get; }

    /// <summary>When it was last changed.</summary>
    public string? UpdatedAt { get; }

    /// <summary>The secret, on a create or rotate answer only. Store it where your runtime reads it; do not print it. Never serialized.</summary>
    [JsonIgnore]
    public string? ClientSecret { get; }

    /// <inheritdoc />
    public override string ToString() => $"Credential {{ Id = {Id}, ClientId = {ClientId}, SecretLast4 = {SecretLast4} }}";
}

/// <summary>A contact to share with a client you invite.</summary>
/// <param name="Email">The email address.</param>
/// <param name="FirstName">The first name.</param>
/// <param name="LastName">The last name.</param>
/// <param name="Title">An optional title.</param>
/// <param name="PhoneNumber">An optional phone number.</param>
public sealed record ContactInput(string Email, string FirstName, string LastName, string? Title = null, string? PhoneNumber = null)
{
    internal JsonObject ToJson()
    {
        var o = new JsonObject { ["email"] = Email, ["first_name"] = FirstName, ["last_name"] = LastName };
        if (Title is not null)
        {
            o["title"] = Title;
        }

        if (PhoneNumber is not null)
        {
            o["phone_number"] = PhoneNumber;
        }

        return o;
    }
}

/// <summary>A package to assign when an invited client accepts.</summary>
/// <param name="ApiPackageId">The package.</param>
/// <param name="EnvironmentId">The environment.</param>
public sealed record PackageInput(string ApiPackageId, string EnvironmentId)
{
    internal JsonObject ToJson() => new() { ["api_package_id"] = ApiPackageId, ["environment_id"] = EnvironmentId };
}

/// <summary>A grant to make when an invited client accepts.</summary>
/// <param name="TargetApplicationId">The target application.</param>
/// <param name="EnvironmentId">The environment.</param>
/// <param name="TargetEndpointId">One endpoint, or <c>null</c> for every endpoint.</param>
public sealed record GrantInput(string TargetApplicationId, string EnvironmentId, string? TargetEndpointId = null)
{
    internal JsonObject ToJson()
    {
        var o = new JsonObject { ["target_application_id"] = TargetApplicationId, ["environment_id"] = EnvironmentId };
        if (TargetEndpointId is not null)
        {
            o["target_endpoint_id"] = TargetEndpointId;
        }

        return o;
    }
}
