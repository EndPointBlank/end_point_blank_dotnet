using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace EndPointBlank.AspNetCore;

/// <summary>Endpoint metadata: this endpoint's EndPointBlank check is enforced by its own endpoint filter.</summary>
internal sealed class EndPointBlankFilterEnforced
{
    public static readonly EndPointBlankFilterEnforced Instance = new();
}

/// <summary>What <c>UseEndPointBlank()</c> recorded about the pipeline it was added to.</summary>
internal sealed class EndPointBlankPipeline
{
    /// <summary>The <c>UseRouting()</c> marker ASP.NET Core sets on the application builder's properties.</summary>
    internal const string RoutingKey = "__EndpointRouteBuilder";

    /// <summary>
    /// The application-builder property <c>UseEndPointBlank()</c> sets to its <see cref="Registration"/>. A
    /// <c>Map()</c>/<c>UseWhen()</c> branch gets a copy-on-write copy of its parent's properties, so a property set
    /// inside a branch never reaches the main pipeline's builder.
    /// </summary>
    internal const string MiddlewareKey = "EndPointBlank.Middleware";

    public bool MiddlewareAdded { get; private set; }

    public void RecordMiddleware(IApplicationBuilder app)
    {
        MiddlewareAdded = true;
        app.Properties[MiddlewareKey] = new Registration(app.Properties.ContainsKey(RoutingKey), app.Properties);
    }

    /// <summary>One <c>UseEndPointBlank()</c> call.</summary>
    internal sealed record Registration(bool RoutingAddedBeforeMiddleware, IDictionary<string, object?> Properties)
    {
        /// <summary>Whether <c>UseRouting()</c> was called explicitly, but only after <c>UseEndPointBlank()</c>.</summary>
        public bool RoutingAddedAfterMiddleware => !RoutingAddedBeforeMiddleware && Properties.ContainsKey(RoutingKey);
    }
}

/// <summary>
/// Refuses to start an application whose minimal API endpoints carry <see cref="EndPointBlankAuthorizedAttribute"/> or
/// <see cref="EndPointBlankAuthenticatedAttribute"/> metadata that nothing would enforce: such metadata is enforced only
/// by <c>UseEndPointBlank()</c> running after routing, and without it the endpoint would be served unprotected.
/// </summary>
internal sealed class PipelineValidationStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        next(app);
        Validate(app.ApplicationServices, app.Properties);
    };

    /// <param name="services">The application's services.</param>
    /// <param name="mainPipeline">The properties of the main pipeline's builder, once it is configured.</param>
    internal static void Validate(IServiceProvider services, IDictionary<string, object?> mainPipeline)
    {
        var endpoints = services.GetService<EndpointDataSource>()?.Endpoints;
        if (endpoints is null)
        {
            return;
        }

        var unenforced = endpoints.Where(NeedsMiddleware).Select(e => e.DisplayName ?? "(unnamed endpoint)").ToList();
        if (unenforced.Count == 0)
        {
            return;
        }

        var pipeline = services.GetService<EndPointBlankPipeline>();
        var list = string.Join(", ", unenforced);
        var registration = mainPipeline.TryGetValue(EndPointBlankPipeline.MiddlewareKey, out var value)
            ? value as EndPointBlankPipeline.Registration
            : null;
        if (registration is null && pipeline is { MiddlewareAdded: true })
        {
            throw new InvalidOperationException(
                $"[EndPointBlankAuthorized]/[EndPointBlankAuthenticated] on {list} is enforced only by app.UseEndPointBlank(), " +
                "which was added only inside a Map()/UseWhen()/MapWhen() branch, so requests outside that branch would be " +
                "served unprotected. Add app.UseEndPointBlank() to the main pipeline after UseRouting(), or use " +
                "RequireEndPointBlankAuthorization()/RequireEndPointBlankAuthentication() instead.");
        }

        if (registration is null)
        {
            throw new InvalidOperationException(
                $"[EndPointBlankAuthorized]/[EndPointBlankAuthenticated] on {list} is enforced only by app.UseEndPointBlank(), " +
                "which was not added, so these endpoints would be served unprotected. Add app.UseEndPointBlank() after " +
                "UseRouting(), or use RequireEndPointBlankAuthorization()/RequireEndPointBlankAuthentication() instead.");
        }

        if (registration.RoutingAddedAfterMiddleware)
        {
            throw new InvalidOperationException(
                $"[EndPointBlankAuthorized]/[EndPointBlankAuthenticated] on {list} is enforced by app.UseEndPointBlank(), but " +
                "UseRouting() was called after it, so no endpoint is known when it runs and these endpoints would be served " +
                "unprotected. Call app.UseEndPointBlank() after UseRouting().");
        }
    }

    /// <summary>
    /// A check enforced neither by its own endpoint filter (the <c>Require...()</c> extensions) nor by MVC's filter
    /// pipeline (controllers, actions and pages): only the middleware enforces it.
    /// </summary>
    internal static bool NeedsMiddleware(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<IEndPointBlankCheckMetadata>() is not null
        && endpoint.Metadata.GetMetadata<EndPointBlankFilterEnforced>() is null
        && endpoint.Metadata.GetMetadata<ActionDescriptor>() is null;
}
