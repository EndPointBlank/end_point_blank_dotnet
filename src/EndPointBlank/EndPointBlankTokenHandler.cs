using System.Net.Http.Headers;

namespace EndPointBlank;

/// <summary>
/// A <see cref="DelegatingHandler"/> that attaches an EndPointBlank access token to every request an
/// <see cref="HttpClient"/> sends to a provider, minted for the request's URL.
/// </summary>
/// <remarks>
/// When no token can be minted the request is not sent: <see cref="TokenUnavailableException"/> propagates
/// from <c>SendAsync</c>. A <c>401</c> from the provider discards the token it was sent with, so the next
/// request mints a fresh one; the 401 itself is returned unchanged.
/// </remarks>
public sealed class EndPointBlankTokenHandler : DelegatingHandler
{
    private readonly EndPointBlankRuntime _runtime;

    /// <summary>Creates the handler.</summary>
    /// <param name="runtime">The runtime whose credential mints the tokens.</param>
    public EndPointBlankTokenHandler(EndPointBlankRuntime runtime)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    }

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri?.ToString() ?? throw new InvalidOperationException("The request has no URI to mint a token for.");
        var header = await _runtime.Authorization.HeaderAsync(url, cancellationToken).ConfigureAwait(false);
        var token = header["Bearer ".Length..];
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            _runtime.AccessTokens.Invalidate(token);
        }

        return response;
    }
}
