using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace EndPointBlank.Tokens;

/// <summary>
/// Why a mint ended the way it did, at the granularity a caller can act on.
/// </summary>
/// <remarks>
/// Decided by the status first and the body second: a response that arrived is never
/// <see cref="TransportError"/>, however unreadable its body. There is deliberately no
/// "should I retry?" flag: two outcomes are worth retrying (<see cref="TransportError"/>,
/// <see cref="ServerError"/>) and the other failures are not.
/// </remarks>
public enum TokenOutcome
{
    /// <summary>A 2xx carrying a non-empty <c>token</c> and the non-empty <c>base_url</c> to key it under.</summary>
    Success,

    /// <summary>401: the credential is invalid or revoked. Retrying cannot help; re-issue it.</summary>
    CredentialRejected,

    /// <summary>Any other 4xx: the environment is not registered or the request was malformed.</summary>
    RequestRejected,

    /// <summary>5xx, or a 2xx that carried no usable mint.</summary>
    ServerError,

    /// <summary>No HTTP status was obtained at all: the network failed, timed out, or retries ran out.</summary>
    TransportError,
}

/// <summary>One mint attempt: the verdict, the HTTP status behind it, and the parsed body if there was one.</summary>
/// <param name="Outcome">The verdict. Branch on this.</param>
/// <param name="Status">The HTTP status, or <c>null</c> when no response arrived.</param>
/// <param name="Payload">
/// The parsed response body, or <c>null</c>. On <see cref="TokenOutcome.Success"/> it carries
/// <c>token</c>, <c>expired_at</c> and <c>base_url</c>.
/// </param>
/// <remarks>
/// <see cref="Payload"/> and <see cref="Token"/> carry the bearer token on success, so neither is printed by
/// <see cref="object.ToString"/> nor written by JSON serialization: logging a result never leaks the token.
/// </remarks>
public sealed record TokenResult(TokenOutcome Outcome, int? Status = null, [property: JsonIgnore] JsonObject? Payload = null)
{
    /// <summary>The minted token on success, else <c>null</c>.</summary>
    [JsonIgnore]
    public string? Token => Outcome == TokenOutcome.Success ? Payload?["token"]?.GetValue<string>() : null;

    /// <summary>The same outcome and status without the payload.</summary>
    /// <returns>The copy.</returns>
    public TokenResult WithoutPayload() => new(Outcome, Status);

    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Outcome = ").Append(Outcome);
        builder.Append(", Status = ").Append(Status?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null");
        builder.Append(", Payload = ").Append(Payload is null ? "null" : "[redacted]");
        return true;
    }
}
