using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EndPointBlank.AspNetCore;

/// <summary>Registers EndPointBlank with an ASP.NET Core application.</summary>
public static class EndPointBlankServiceCollectionExtensions
{
    /// <summary>
    /// Adds the EndPointBlank runtime (a singleton <see cref="EndPointBlankRuntime"/>), the error reporting
    /// <see cref="IExceptionHandler"/> and, unless turned off, endpoint registration at startup. Settings not
    /// given here fall back to the <c>ENDPOINTBLANK_*</c> environment variables (<c>ENDPOINTBLANK_CLIENT_ID</c>, ...).
    /// </summary>
    /// <remarks>
    /// A runtime registered before this call is kept, so a test can supply one with a stub intake handler.
    /// </remarks>
    /// <param name="services">The services.</param>
    /// <param name="configure">Sets the runtime's settings.</param>
    /// <param name="configureAspNetCore">Sets the integration's settings.</param>
    /// <returns>The services.</returns>
    public static IServiceCollection AddEndPointBlank(
        this IServiceCollection services,
        Action<EndPointBlankOptions>? configure = null,
        Action<EndPointBlankAspNetCoreOptions>? configureAspNetCore = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = services.AddOptions<EndPointBlankAspNetCoreOptions>();
        if (configureAspNetCore is not null)
        {
            options.Configure(configureAspNetCore);
        }

        services.TryAddSingleton(provider =>
        {
            var settings = new EndPointBlankOptions();
            configure?.Invoke(settings);
            return new EndPointBlankRuntime(
                settings,
                provider.GetService<ILoggerFactory>(),
                timeProvider: provider.GetService<TimeProvider>());
        });

        services.TryAddSingleton<EndPointBlankPipeline>();
        services.TryAddEnumerable(ServiceDescriptor.Transient<IStartupFilter, PipelineValidationStartupFilter>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<MatcherPolicy, CheckedEndpointMatcherPolicy>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExceptionHandler, EndPointBlankExceptionHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, EndpointRegistrar>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, ReportFlushService>());
        return services;
    }

    /// <summary>
    /// Adds <see cref="ReportInteractionMiddleware"/>. Call it after <c>UseRouting()</c> (implicit in minimal
    /// hosting) so the matched route pattern and endpoint metadata are known, and before the endpoints run.
    /// </summary>
    /// <remarks>
    /// <see cref="EndPointBlankAuthorizedAttribute"/>/<see cref="EndPointBlankAuthenticatedAttribute"/> metadata on a
    /// minimal API endpoint is enforced only by this middleware. The application refuses to start when such an
    /// endpoint exists and this middleware is missing or runs before an explicit <c>UseRouting()</c>. CORS preflight
    /// requests to an endpoint with CORS metadata are left to <c>UseCors()</c> (they carry no credentials), so the
    /// order relative to <c>UseCors()</c> does not matter; a preflight no CORS policy answers is checked before the
    /// endpoint's handler runs, so it is refused rather than reaching a protected handler.
    /// </remarks>
    /// <param name="app">The application.</param>
    /// <returns>The application.</returns>
    public static IApplicationBuilder UseEndPointBlank(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.ApplicationServices.GetService<EndPointBlankPipeline>()?.RecordMiddleware(app);
        return app.UseMiddleware<ReportInteractionMiddleware>();
    }

    /// <summary>
    /// Requires an EndPointBlank grant covering these endpoints for the caller (see
    /// <see cref="EndPointBlankAuthorizedAttribute"/>). Enforced by an endpoint filter, so it also works
    /// without <c>UseEndPointBlank()</c>.
    /// </summary>
    /// <typeparam name="TBuilder">The builder type.</typeparam>
    /// <param name="builder">The endpoint or group.</param>
    /// <returns>The builder.</returns>
    public static TBuilder RequireEndPointBlankAuthorization<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireCheck(new EndPointBlankAuthorizedAttribute());

    /// <summary>
    /// Requires the caller's credential to be valid (see <see cref="EndPointBlankAuthenticatedAttribute"/>).
    /// </summary>
    /// <typeparam name="TBuilder">The builder type.</typeparam>
    /// <param name="builder">The endpoint or group.</param>
    /// <returns>The builder.</returns>
    public static TBuilder RequireEndPointBlankAuthentication<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireCheck(new EndPointBlankAuthenticatedAttribute());

    /// <summary>Declares the API versions these endpoints serve, published by endpoint registration.</summary>
    /// <typeparam name="TBuilder">The builder type.</typeparam>
    /// <param name="builder">The endpoint or group.</param>
    /// <param name="versions">The versions, the number alone: <c>"1", "2"</c>, not <c>"v1"</c>. They are compared exactly.</param>
    /// <returns>The builder.</returns>
    public static TBuilder WithEndPointBlankVersions<TBuilder>(this TBuilder builder, params string[] versions)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.WithMetadata(new EndPointBlankVersionsAttribute(versions));
    }

    /// <summary>
    /// Sends this application's endpoints (every route endpoint, with its HTTP methods and declared versions)
    /// to EndPointBlank now. Useful when <see cref="EndPointBlankAspNetCoreOptions.RegisterEndpointsOnStartup"/>
    /// is off.
    /// </summary>
    /// <param name="services">The application's services.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Intake's answer, or <c>null</c> when it was not sent or never answered.</returns>
    public static Task<IntakeResponse?> RegisterEndPointBlankEndpointsAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        return EndpointRegistrar.RegisterAsync(services, cancellationToken);
    }

    /// <summary>
    /// Adds <see cref="EndPointBlankTokenHandler"/> to a typed or named <see cref="HttpClient"/>, so every
    /// request it sends carries an EndPointBlank access token for its URL.
    /// </summary>
    /// <param name="builder">The client builder.</param>
    /// <returns>The builder.</returns>
    public static IHttpClientBuilder AddEndPointBlankTokens(this IHttpClientBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddHttpMessageHandler(provider => new EndPointBlankTokenHandler(provider.GetRequiredService<EndPointBlankRuntime>()));
    }

    private static TBuilder RequireCheck<TBuilder>(this TBuilder builder, IEndPointBlankCheckMetadata check)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.WithMetadata(check, EndPointBlankFilterEnforced.Instance);
        builder.AddEndpointFilter(async (context, next) =>
        {
            var refusal = await EndPointBlankGate.CheckAsync(context.HttpContext, check.Check).ConfigureAwait(false);
            return refusal is null ? await next(context).ConfigureAwait(false) : EndPointBlankGate.RefusalResult(refusal);
        });
        return builder;
    }
}

/// <summary>
/// Reports an exception that <c>UseExceptionHandler()</c> caught as an application error, once per request,
/// and leaves the response to the next handler.
/// </summary>
internal sealed class EndPointBlankExceptionHandler : IExceptionHandler
{
    private readonly EndPointBlankRuntime _runtime;

    public EndPointBlankExceptionHandler(EndPointBlankRuntime runtime)
    {
        _runtime = runtime;
    }

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        await ReportInteractionMiddleware.ReportOnceAsync(httpContext, _runtime, exception).ConfigureAwait(false);
        return false;
    }
}
