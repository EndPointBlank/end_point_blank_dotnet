using EndPointBlank.Tokens;

namespace EndPointBlank;

/// <summary>
/// Raised by <see cref="Authorization.HeaderAsync"/> when no access token could be minted for the URL
/// about to be called.
/// </summary>
/// <remarks>
/// The SDK never sends this service's <c>ClientId</c>/<c>ClientSecret</c> to a provider, so there is no
/// Basic-auth fallback: do not catch this and send Basic yourself. The message says why in fixed words,
/// never intake's response body or an exception's text.
/// </remarks>
public sealed class TokenUnavailableException : Exception
{
    /// <summary>The one sentence every instance carries.</summary>
    public const string CredentialsNeverSent =
        "EndPointBlank never sends this service's client_id/client_secret to a provider, so there is no " +
        "Basic-auth fallback and the call must not be made without a token.";

    /// <summary>Creates the exception.</summary>
    /// <param name="baseUrl">The URL a token was requested for; it is stripped before it is kept.</param>
    /// <param name="failure">The failed mint's result; kept without its payload.</param>
    /// <param name="cause">The exception the mint raised, if it raised.</param>
    /// <param name="unexpected">Whether the mint raised rather than reporting a failure.</param>
    public TokenUnavailableException(string? baseUrl, TokenResult? failure = null, Exception? cause = null, bool unexpected = false)
        : base(BuildMessage(TargetUrl.Strip(baseUrl), failure, unexpected), cause)
    {
        BaseUrl = TargetUrl.Strip(baseUrl);
        Failure = failure?.WithoutPayload();
        Unexpected = unexpected;
    }

    /// <summary>The URL a token was requested for, stripped to scheme, host, port and path; <c>null</c> when unparseable.</summary>
    public string? BaseUrl { get; }

    /// <summary>The outcome and HTTP status of the failed mint made for this call (without its payload).</summary>
    public TokenResult? Failure { get; }

    /// <summary>The failed mint's outcome, or <c>null</c> if unknown. Branch on this to decide whether to retry.</summary>
    public TokenOutcome? Outcome => Failure?.Outcome;

    /// <summary>The HTTP status intake answered the mint with, or <c>null</c> when none arrived.</summary>
    public int? Status => Failure?.Status;

    /// <summary>
    /// <c>true</c> when the mint raised rather than reporting a failure: a bug or a malformed request, not
    /// an unreachable intake. The exception is <see cref="Exception.InnerException"/>.
    /// </summary>
    public bool Unexpected { get; }

    private static string BuildMessage(string? stripped, TokenResult? failure, bool unexpected)
    {
        var url = stripped ?? "the requested URL (not shown: it could not be parsed)";
        return $"Could not mint an EndPointBlank access token for {url}: {Reason(failure, unexpected)}. {CredentialsNeverSent}";
    }

    private static string Reason(TokenResult? failure, bool unexpected)
    {
        if (unexpected)
        {
            return "the token request failed unexpectedly";
        }

        if (failure is null)
        {
            return "the token request failed for an unknown reason";
        }

        var http = failure.Status is { } status ? $" (HTTP {status})" : string.Empty;
        return failure.Outcome switch
        {
            TokenOutcome.CredentialRejected =>
                $"intake rejected this application's client credential{http}; retrying cannot help -- re-issue the credential",
            TokenOutcome.RequestRejected =>
                $"intake refused the token request{http}; check the URL and that a grant covers the target",
            TokenOutcome.ServerError => $"intake failed to issue a token{http}; this may be transient",
            TokenOutcome.TransportError =>
                "intake could not be reached (timeout, connection refused or retries exhausted); this may be transient",
            _ => "the token request failed for an unknown reason",
        };
    }
}
