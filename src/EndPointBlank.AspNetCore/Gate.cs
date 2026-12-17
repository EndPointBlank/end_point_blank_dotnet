using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace EndPointBlank.AspNetCore;

/// <summary>Which EndPointBlank check an endpoint requires.</summary>
public enum EndPointBlankCheck
{
    /// <summary>A grant must cover this endpoint for the caller (<c>Authorization</c>, cached).</summary>
    Authorize,

    /// <summary>The caller's credential must be valid (<c>Authentication</c>, never cached).</summary>
    Authenticate,
}

/// <summary>Endpoint metadata naming the EndPointBlank check an endpoint requires.</summary>
public interface IEndPointBlankCheckMetadata
{
    /// <summary>The check.</summary>
    EndPointBlankCheck Check { get; }
}

/// <summary>
/// Runs the EndPointBlank check for one request: the matched route pattern (never the concrete URL), the
/// detected version and the caller's own <c>Authorization</c> header go to intake's <c>/api/authorize</c>.
/// </summary>
public static class EndPointBlankGate
{
    private const string DoneKey = "EndPointBlank.Gate.Done";

    /// <summary>
    /// Checks <paramref name="context"/> once per request and route pattern (a re-executed request matched to
    /// another endpoint is checked for that endpoint: the first endpoint's answer does not cover it). Answers <c>null</c> when it may proceed, or the
    /// refusal: intake's status (401, 403, ...) or 503 when intake could not be asked.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="check">The check to run.</param>
    /// <returns>The refusal, or <c>null</c>.</returns>
    public static async Task<UnauthorizedException?> CheckAsync(HttpContext context, EndPointBlankCheck check)
    {
        ArgumentNullException.ThrowIfNull(context);
        var runtime = context.RequestServices.GetRequiredService<EndPointBlankRuntime>();
        var state = RequestStore.Current;
        var request = state?.Request ?? context.ToInboundRequest();
        var path = context.RoutePattern() ?? request.Path;
        var key = DoneKey + "." + check + "." + path;
        if (context.Items.TryGetValue(key, out var done) && done is UnauthorizedException or true)
        {
            return done as UnauthorizedException;
        }

        if (state is not null)
        {
            state.RoutePattern ??= context.RoutePattern();
        }

        var version = VersionFinder.Find(request, runtime.Options);
        var response = check == EndPointBlankCheck.Authorize
            ? await runtime.Authorizer.AuthorizeAsync(request, path, version, context.RequestAborted).ConfigureAwait(false)
            : await runtime.Authorizer.AuthenticateAsync(request, path, version, cancellationToken: context.RequestAborted).ConfigureAwait(false);

        UnauthorizedException? refusal = null;
        if (response is null || response.StatusCode != 201)
        {
            refusal = UnauthorizedException.From(response, check == EndPointBlankCheck.Authorize ? "Authorization" : "Authentication");
        }

        context.Items[key] = (object?)refusal ?? true;
        return refusal;
    }

    /// <summary>Forgets this request's earlier check answers, so a re-executed endpoint is checked for itself.</summary>
    internal static void Forget(HttpContext context)
    {
        foreach (var key in context.Items.Keys.OfType<string>().Where(k => k.StartsWith(DoneKey + ".", StringComparison.Ordinal)).ToList())
        {
            context.Items.Remove(key);
        }
    }

    /// <summary>Writes a refusal as its status and <c>{"error": "..."}</c>.</summary>
    /// <param name="context">The request.</param>
    /// <param name="refusal">The refusal.</param>
    /// <returns>A task that completes when written.</returns>
    public static Task WriteRefusalAsync(HttpContext context, UnauthorizedException refusal)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(refusal);
        context.Response.StatusCode = refusal.StatusCode;
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsync(RefusalJson(refusal), context.RequestAborted);
    }

    internal static string RefusalJson(UnauthorizedException refusal) => new JsonObject { ["error"] = refusal.Message }.ToJsonString();

    internal static IResult RefusalResult(UnauthorizedException refusal) =>
        Results.Text(RefusalJson(refusal), "application/json", statusCode: refusal.StatusCode);
}
