using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace EndPointBlank.AspNetCore;

/// <summary>
/// Requires an EndPointBlank grant covering this endpoint for the caller. Works on MVC controllers and
/// actions (as an authorization filter) and as minimal API metadata (enforced by <c>UseEndPointBlank()</c>
/// only: the application refuses to start if that middleware is missing or runs before routing; prefer
/// <c>RequireEndPointBlankAuthorization()</c>, which needs no middleware). Successful results are cached for <c>CacheTtl</c>
/// seconds; the caller and any deprecation are recorded on the request.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true, AllowMultiple = false)]
public sealed class EndPointBlankAuthorizedAttribute : Attribute, IAsyncAuthorizationFilter, IEndPointBlankCheckMetadata
{
    /// <inheritdoc />
    public EndPointBlankCheck Check => EndPointBlankCheck.Authorize;

    /// <inheritdoc />
    public Task OnAuthorizationAsync(AuthorizationFilterContext context) => EndPointBlankFilters.RunAsync(context, Check);
}

/// <summary>
/// Requires the caller's credential to be valid (never cached). Works like <see cref="EndPointBlankAuthorizedAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true, AllowMultiple = false)]
public sealed class EndPointBlankAuthenticatedAttribute : Attribute, IAsyncAuthorizationFilter, IEndPointBlankCheckMetadata
{
    /// <inheritdoc />
    public EndPointBlankCheck Check => EndPointBlankCheck.Authenticate;

    /// <inheritdoc />
    public Task OnAuthorizationAsync(AuthorizationFilterContext context) => EndPointBlankFilters.RunAsync(context, Check);
}

/// <summary>
/// Declares the API versions an endpoint serves, published by endpoint registration. Lifecycle state
/// (Current, Deprecated, ...) is managed in the EndPointBlank portal, not here. Repeatable; versions merge in
/// declaration order without duplicates.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Delegate, Inherited = true, AllowMultiple = true)]
public sealed class EndPointBlankVersionsAttribute : Attribute
{
    /// <summary>Declares versions.</summary>
    /// <param name="versions">The versions, the number alone: <c>"1", "2"</c>, not <c>"v1"</c>. They are compared exactly.</param>
    public EndPointBlankVersionsAttribute(params string[] versions)
    {
        Versions = versions ?? Array.Empty<string>();
    }

    /// <summary>The versions.</summary>
    public IReadOnlyList<string> Versions { get; }
}

internal static class EndPointBlankFilters
{
    public static async Task RunAsync(AuthorizationFilterContext context, EndPointBlankCheck check)
    {
        var refusal = await EndPointBlankGate.CheckAsync(context.HttpContext, check).ConfigureAwait(false);
        if (refusal is not null)
        {
            context.Result = new ContentResult
            {
                StatusCode = refusal.StatusCode,
                ContentType = "application/json",
                Content = EndPointBlankGate.RefusalJson(refusal),
            };
        }
    }
}
