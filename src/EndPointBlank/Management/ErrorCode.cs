namespace EndPointBlank.Management;

/// <summary>
/// Every <c>error.code</c> the management API documents. <see cref="ManagementApiException.Code"/> is a
/// plain string, so a code this version does not know is still raised with the code as sent.
/// <see cref="ConnectionError"/>, <see cref="RequestError"/> and <see cref="InvalidResponse"/> are this
/// SDK's own; <see cref="AssignmentDerivesNothing"/> appears only as a warning beside a 2xx answer.
/// </summary>
public static class ErrorCode
{
#pragma warning disable CS1591 // Each constant is its own wire value.
    public const string MissingKey = "missing_key";
    public const string InvalidKey = "invalid_key";
    public const string RuntimeCredentialRefused = "runtime_credential_refused";
    public const string InsufficientScope = "insufficient_scope";
    public const string AuditUnavailable = "audit_unavailable";
    public const string RateLimited = "rate_limited";
    public const string PlanLimit = "plan_limit";
    public const string ValidationFailed = "validation_failed";
    public const string NotFound = "not_found";
    public const string InvalidPagination = "invalid_pagination";
    public const string InvalidFilter = "invalid_filter";
    public const string InvalidIdempotencyKey = "invalid_idempotency_key";
    public const string IdempotencyKeyReused = "idempotency_key_reused";
    public const string IdempotencyRequestInProgress = "idempotency_request_in_progress";
    public const string IdempotencyReplayUnavailable = "idempotency_replay_unavailable";
    public const string BadRequest = "bad_request";
    public const string InternalServerError = "internal_server_error";
    public const string HasDependents = "has_dependents";
    public const string Protected = "protected";
    public const string InvalidEnvironmentBaseUrls = "invalid_environment_base_urls";
    public const string ApiPackageAssigned = "api_package_assigned";
    public const string IntakeSyncFailed = "intake_sync_failed";
    public const string DeleteRefused = "delete_refused";
    public const string IntakeCredential = "intake_credential";
    public const string IntakeRejected = "intake_rejected";
    public const string IntakeUnavailable = "intake_unavailable";
    public const string InvalidContacts = "invalid_contacts";
    public const string InvalidPackages = "invalid_packages";
    public const string InvalidGrants = "invalid_grants";
    public const string InvalidManaged = "invalid_managed";
    public const string ClientNotAccepted = "client_not_accepted";
    public const string ClientAccepted = "client_accepted";
    public const string ClientNotManaged = "client_not_managed";
    public const string AlreadyAMember = "already_a_member";
    public const string AlreadyInvited = "already_invited";
    public const string InviteAccepted = "invite_accepted";
    public const string InviteNotOpen = "invite_not_open";
    public const string InviteRateLimited = "invite_rate_limited";
    public const string NotAnEmailInvite = "not_an_email_invite";
    public const string ClientBeingRemoved = "client_being_removed";
    public const string ClientNotRemovable = "client_not_removable";
    public const string ReturnToNotRegistered = "return_to_not_registered";
    public const string ReturnUrlNotRegistered = "return_url_not_registered";
    public const string OwnerEmailMissing = "owner_email_missing";
    public const string ManagedClientHasCredentials = "managed_client_has_credentials";
    public const string ApiPackageNotFound = "api_package_not_found";
    public const string EnvironmentNotFound = "environment_not_found";
    public const string AlreadyAssigned = "already_assigned";
    public const string NothingPublishedInEnvironment = "nothing_published_in_environment";
    public const string ApplicationNotFound = "application_not_found";
    public const string EndpointNotFound = "endpoint_not_found";
    public const string EnvironmentNotInApplication = "environment_not_in_application";
    public const string AlreadyGranted = "already_granted";
    public const string GrantRevokedConcurrently = "grant_revoked_concurrently";
    public const string AssignmentDerivesNothing = "assignment_derives_nothing";
    public const string ConnectionError = "connection_error";
    public const string RequestError = "request_error";
    public const string InvalidResponse = "invalid_response";
#pragma warning restore CS1591

    /// <summary>Every code listed here.</summary>
    public static IReadOnlyList<string> All { get; } = typeof(ErrorCode)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f.IsLiteral)
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToArray();
}
