using System.Text.Json;
using System.Text.Json.Nodes;

namespace EndPointBlank;

/// <summary>
/// A request refused by EndPointBlank's authenticate or authorize check.
/// </summary>
/// <remarks>
/// <see cref="StatusCode"/> carries intake's verdict: 401 means the credential was not accepted, 403 that
/// the credential is fine but no grant covers this endpoint, 503 that the check could not be made at all.
/// Unauthorized access is expected traffic, so the middleware never reports this as an application error.
/// </remarks>
public sealed class UnauthorizedException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">Why the request was refused.</param>
    /// <param name="statusCode">The refusing status; defaults to 401.</param>
    public UnauthorizedException(string message = "", int statusCode = 401) : base(message)
    {
        StatusCode = statusCode;
    }

    /// <summary>The status intake answered with (401, 403, ...), or 503 when it did not answer.</summary>
    public int StatusCode { get; }

    /// <summary>
    /// The refusal for a non-201 answer to intake's authenticate or authorize call.
    /// </summary>
    /// <param name="response">Intake's answer, or <c>null</c> when it never answered.</param>
    /// <param name="action"><c>"Authentication"</c> or <c>"Authorization"</c>.</param>
    /// <returns>The exception to raise or render.</returns>
    public static UnauthorizedException From(IntakeResponse? response, string action)
    {
        if (response is null)
        {
            // Nothing refused this caller, so 401 would blame a credential that was never judged.
            return new UnauthorizedException($"{action} failed: {action} service unavailable", 503);
        }

        var reason = response.Body ?? string.Empty;
        try
        {
            if (JsonNode.Parse(response.Body ?? string.Empty) is JsonObject body && body.TryGetPropertyValue("error", out var error))
            {
                reason = error is JsonValue value && value.TryGetValue<string>(out var text) ? text : error?.ToJsonString() ?? "null";
            }
        }
        catch (JsonException)
        {
            // Not JSON: the raw body is the reason.
        }

        return new UnauthorizedException($"{action} failed: {reason}", response.StatusCode);
    }
}
