using EndPointBlank.Tokens;

namespace EndPointBlank;

/// <summary>
/// Builds the <c>Authorization</c> header for an outbound call to a provider: another application you
/// are about to call.
/// </summary>
/// <remarks>
/// It only ever answers <c>Bearer &lt;token&gt;</c>, minting a token for that target if none is held. It
/// never falls back to HTTP Basic: this service's <c>ClientId</c>/<c>ClientSecret</c> must never reach a
/// provider. The SDK's own calls to its intake authenticate with Basic through an internal helper.
/// </remarks>
public sealed class Authorization
{
    private readonly AccessTokens _tokens;

    internal Authorization(AccessTokens tokens)
    {
        _tokens = tokens;
    }

    /// <summary>The <c>Authorization</c> header value for an outbound call to <paramref name="url"/>.</summary>
    /// <param name="url">
    /// The URL you are about to call (not a hostname). Userinfo, query and fragment are removed before the
    /// token request; they are never sent to intake, logged, or kept on the error.
    /// </param>
    /// <param name="cancellationToken">Cancels the mint.</param>
    /// <returns><c>"Bearer &lt;token&gt;"</c>.</returns>
    /// <exception cref="ArgumentException">When the URL is empty or is not an absolute http or https URL with a host. No request is made.</exception>
    /// <exception cref="ConfigurationException">When the client ID or secret is missing. No request is made.</exception>
    /// <exception cref="TokenUnavailableException">When no token could be minted. The credential is not sent in its place.</exception>
    public async Task<string> HeaderAsync(string url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(url))
        {
            throw new ArgumentException(
                "Authorization.HeaderAsync requires the URL you are about to call; a provider call is only ever authorized " +
                "with a Bearer token minted for it.",
                nameof(url));
        }

        var stripped = TargetUrl.Strip(url)
            ?? throw new ArgumentException(
                "Authorization.HeaderAsync requires an absolute http or https URL with a host, such as https://api.example.com/orders.",
                nameof(url));

        TokenResult result;
        try
        {
            result = await _tokens.TokenResultAsync(stripped, cancellationToken).ConfigureAwait(false);
        }
        catch (ConfigurationException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new TokenUnavailableException(stripped, new TokenResult(TokenOutcome.TransportError), ex, unexpected: true);
        }

        if (result.Outcome == TokenOutcome.Success)
        {
            return "Bearer " + result.Token;
        }

        throw new TokenUnavailableException(stripped, result);
    }
}
