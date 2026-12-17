using System.Text.Json.Nodes;

namespace EndPointBlank.Management;

/// <summary>
/// A management API request that did not succeed. Match on <see cref="Code"/> (compare with
/// <see cref="ErrorCode"/>) or catch a subclass. The management key is never part of an error.
/// </summary>
public class ManagementApiException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="apiMessage">The API's human-readable message.</param>
    /// <param name="code">The API's code.</param>
    /// <param name="status">The HTTP status, or <c>null</c> when no response arrived.</param>
    /// <param name="details">The API's <c>error.details</c>.</param>
    /// <param name="retryAfter">Seconds from <c>Retry-After</c>.</param>
    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The path under <c>/api/v1</c>.</param>
    /// <param name="location">The <c>Location</c> header, if sent.</param>
    public ManagementApiException(
        string apiMessage,
        string code,
        int? status = null,
        JsonNode? details = null,
        double? retryAfter = null,
        string? method = null,
        string? path = null,
        string? location = null)
        : base(Format(apiMessage, code, status, method, path))
    {
        ApiMessage = apiMessage;
        Code = code;
        Status = status;
        Details = details;
        RetryAfter = retryAfter;
        Method = method;
        Path = path;
        Location = location;
    }

    /// <summary>The API's <c>error.code</c>; <c>http_&lt;status&gt;</c> for an error body that is not the API's shape.</summary>
    public string Code { get; }

    /// <summary>The API's <c>error.message</c>, for people; may change.</summary>
    public string ApiMessage { get; }

    /// <summary>The HTTP status, or <c>null</c> when no response arrived.</summary>
    public int? Status { get; }

    /// <summary>The API's <c>error.details</c> (field errors for <c>validation_failed</c>, <c>published_in</c> ...), or <c>null</c>.</summary>
    public JsonNode? Details { get; }

    /// <summary>Seconds the <c>Retry-After</c> header asked for, or <c>null</c>.</summary>
    public double? RetryAfter { get; }

    /// <summary>The request's HTTP method.</summary>
    public string? Method { get; }

    /// <summary>The request's path under <c>/api/v1</c> (no query string).</summary>
    public string? Path { get; }

    /// <summary>The <c>Location</c> header the API sent, naming the resource an error is about.</summary>
    public string? Location { get; }

    private static string Format(string message, string code, int? status, string? method, string? path)
    {
        var where = method is not null && path is not null ? $" ({method} {path})" : string.Empty;
        var prefix = status is { } s ? $"{s} " : string.Empty;
        return $"{prefix}{code}: {message}{where}";
    }

    internal static ManagementApiException Create(
        string apiMessage, string code, int? status, JsonNode? details, double? retryAfter, string? method, string? path, string? location)
    {
        Type type = code switch
        {
            ErrorCode.MissingKey or ErrorCode.InvalidKey or ErrorCode.RuntimeCredentialRefused => typeof(ManagementAuthenticationException),
            ErrorCode.InsufficientScope => typeof(InsufficientScopeException),
            ErrorCode.PlanLimit => typeof(PlanLimitException),
            ErrorCode.NotFound => typeof(NotFoundException),
            ErrorCode.ValidationFailed => typeof(ValidationFailedException),
            ErrorCode.RateLimited => typeof(RateLimitedException),
            ErrorCode.IdempotencyReplayUnavailable => typeof(IdempotencyReplayUnavailableException),
            ErrorCode.AuditUnavailable or ErrorCode.IntakeUnavailable => typeof(ServiceUnavailableException),
            ErrorCode.InternalServerError => typeof(ServerErrorException),
            ErrorCode.ConnectionError => typeof(ManagementConnectionException),
            ErrorCode.InvalidResponse => typeof(InvalidResponseException),
            _ => status switch
            {
                400 => typeof(BadRequestException),
                401 => typeof(ManagementAuthenticationException),
                402 => typeof(PlanLimitException),
                403 => typeof(InsufficientScopeException),
                404 => typeof(NotFoundException),
                409 => typeof(ConflictException),
                422 => typeof(RequestRefusedException),
                429 => typeof(RateLimitedException),
                503 => typeof(ServiceUnavailableException),
                >= 500 => typeof(ServerErrorException),
                _ => typeof(ManagementApiException),
            },
        };

        return (ManagementApiException)Activator.CreateInstance(type, apiMessage, code, status, details, retryAfter, method, path, location)!;
    }
}


/// <summary>No response arrived (connection refused or dropped, DNS, TLS, timeout). <c>connection_error</c>; <c>Status</c> is <c>null</c>.</summary>
public sealed class ManagementConnectionException : ManagementApiException
{
    /// <inheritdoc cref="ManagementApiException(string, string, int?, JsonNode?, double?, string?, string?, string?)"/>
    public ManagementConnectionException(string apiMessage, string code, int? status = null, JsonNode? details = null, double? retryAfter = null, string? method = null, string? path = null, string? location = null)
        : base(apiMessage, code, status, details, retryAfter, method, path, location)
    {
    }
}

/// <summary>A 2xx answer this SDK could not read as JSON, or one without its <c>data</c>. <c>invalid_response</c>.</summary>
public sealed class InvalidResponseException : ManagementApiException
{
    /// <inheritdoc cref="ManagementApiException(string, string, int?, JsonNode?, double?, string?, string?, string?)"/>
    public InvalidResponseException(string apiMessage, string code, int? status = null, JsonNode? details = null, double? retryAfter = null, string? method = null, string? path = null, string? location = null)
        : base(apiMessage, code, status, details, retryAfter, method, path, location)
    {
    }
}

/// <summary>400: <c>invalid_pagination</c>, <c>invalid_idempotency_key</c>, <c>bad_request</c> and any other 400.</summary>
public sealed class BadRequestException : ManagementApiException
{
    /// <inheritdoc cref="ManagementApiException(string, string, int?, JsonNode?, double?, string?, string?, string?)"/>
    public BadRequestException(string apiMessage, string code, int? status = null, JsonNode? details = null, double? retryAfter = null, string? method = null, string? path = null, string? location = null)
        : base(apiMessage, code, status, details, retryAfter, method, path, location)
    {
    }
}

/// <summary>401: <c>missing_key</c>, <c>invalid_key</c>, <c>runtime_credential_refused</c>.</summary>
public sealed class ManagementAuthenticationException : ManagementApiException
{
    /// <inheritdoc cref="ManagementApiException(string, string, int?, JsonNode?, double?, string?, string?, string?)"/>
    public ManagementAuthenticationException(string apiMessage, string code, int? status = null, JsonNode? details = null, double? retryAfter = null, string? method = null, string? path = null, string? location = null)
        : base(apiMessage, code, status, details, retryAfter, method, path, location)
    {
    }
}

/// <summary>402 <c>plan_limit</c>: the plan's limit for this resource is reached.</summary>
public sealed class PlanLimitException : ManagementApiException
{
    /// <inheritdoc cref="ManagementApiException(string, string, int?, JsonNode?, double?, string?, string?, string?)"/>
    public PlanLimitException(string apiMessage, string code, int? status = null, JsonNode? details = null, double? retryAfter = null, string? method = null, string? path = null, string? location = null)
        : base(apiMessage, code, status, details, retryAfter, method, path, location)
    {
    }
}

/// <summary>403 <c>insufficient_scope</c>: a read key tried to write.</summary>
public sealed class InsufficientScopeException : ManagementApiException
{
    /// <inheritdoc cref="ManagementApiException(string, string, int?, JsonNode?, double?, string?, string?, string?)"/>
    public InsufficientScopeException(string apiMessage, string code, int? status = null, JsonNode? details = null, double? retryAfter = null, string? method = null, string? path = null, string? location = null)
        : base(apiMessage, code, status, details, retryAfter, method, path, location)
    {
    }
}

/// <summary>404 <c>not_found</c>: no such resource in your organization (another organization's id answers this too).</summary>
public sealed class NotFoundException : ManagementApiException
{
    /// <inheritdoc cref="ManagementApiException(string, string, int?, JsonNode?, double?, string?, string?, string?)"/>
    public NotFoundException(string apiMessage, string code, int? status = null, JsonNode? details = null, double? retryAfter = null, string? method = null, string? path = null, string? location = null)
        : base(apiMessage, code, status, details, retryAfter, method, path, location)
    {
    }
}

/// <summary>409: <c>idempotency_request_in_progress</c>, <c>intake_credential</c>, <c>grant_revoked_concurrently</c>, <c>already_invited</c> and any other 409.</summary>
public class ConflictException : ManagementApiException
{
    /// <inheritdoc cref="ManagementApiException(string, string, int?, JsonNode?, double?, string?, string?, string?)"/>
    public ConflictException(string apiMessage, string code, int? status = null, JsonNode? details = null, double? retryAfter = null, string? method = null, string? path = null, string? location = null)
        : base(apiMessage, code, status, details, retryAfter, method, path, location)
    {
    }
}

/// <summary>
/// 409 <c>idempotency_replay_unavailable</c>: an earlier request with this Idempotency-Key succeeded and its
/// answer held a once-only secret or link. Do not retry: read the resource (<see cref="ManagementApiException.Location"/>);
/// rotate the credential if its secret was lost; for a portal session, create a new one with a new key.
/// </summary>
public sealed class IdempotencyReplayUnavailableException : ConflictException
{
    /// <inheritdoc cref="ManagementApiException(string, string, int?, JsonNode?, double?, string?, string?, string?)"/>
    public IdempotencyReplayUnavailableException(string apiMessage, string code, int? status = null, JsonNode? details = null, double? retryAfter = null, string? method = null, string? path = null, string? location = null)
        : base(apiMessage, code, status, details, retryAfter, method, path, location)
    {
    }
}

/// <summary>422 <c>validation_failed</c>: <see cref="ManagementApiException.Details"/> lists the invalid fields.</summary>
public sealed class ValidationFailedException : ManagementApiException
{
    /// <inheritdoc cref="ManagementApiException(string, string, int?, JsonNode?, double?, string?, string?, string?)"/>
    public ValidationFailedException(string apiMessage, string code, int? status = null, JsonNode? details = null, double? retryAfter = null, string? method = null, string? path = null, string? location = null)
        : base(apiMessage, code, status, details, retryAfter, method, path, location)
    {
    }
}

/// <summary>422 with any other code: the request was understood and refused (<c>has_dependents</c>, <c>already_assigned</c> ...).</summary>
public sealed class RequestRefusedException : ManagementApiException
{
    /// <inheritdoc cref="ManagementApiException(string, string, int?, JsonNode?, double?, string?, string?, string?)"/>
    public RequestRefusedException(string apiMessage, string code, int? status = null, JsonNode? details = null, double? retryAfter = null, string? method = null, string? path = null, string? location = null)
        : base(apiMessage, code, status, details, retryAfter, method, path, location)
    {
    }
}

/// <summary>429 <c>rate_limited</c> or <c>invite_rate_limited</c>; <see cref="ManagementApiException.RetryAfter"/> says how long to wait.</summary>
public sealed class RateLimitedException : ManagementApiException
{
    /// <inheritdoc cref="ManagementApiException(string, string, int?, JsonNode?, double?, string?, string?, string?)"/>
    public RateLimitedException(string apiMessage, string code, int? status = null, JsonNode? details = null, double? retryAfter = null, string? method = null, string? path = null, string? location = null)
        : base(apiMessage, code, status, details, retryAfter, method, path, location)
    {
    }
}

/// <summary>5xx: <c>internal_server_error</c> and any other 5xx.</summary>
public class ServerErrorException : ManagementApiException
{
    /// <inheritdoc cref="ManagementApiException(string, string, int?, JsonNode?, double?, string?, string?, string?)"/>
    public ServerErrorException(string apiMessage, string code, int? status = null, JsonNode? details = null, double? retryAfter = null, string? method = null, string? path = null, string? location = null)
        : base(apiMessage, code, status, details, retryAfter, method, path, location)
    {
    }
}

/// <summary>503: <c>audit_unavailable</c> or <c>intake_unavailable</c>. Nothing was changed; safe to retry.</summary>
public sealed class ServiceUnavailableException : ServerErrorException
{
    /// <inheritdoc cref="ManagementApiException(string, string, int?, JsonNode?, double?, string?, string?, string?)"/>
    public ServiceUnavailableException(string apiMessage, string code, int? status = null, JsonNode? details = null, double? retryAfter = null, string? method = null, string? path = null, string? location = null)
        : base(apiMessage, code, status, details, retryAfter, method, path, location)
    {
    }
}
