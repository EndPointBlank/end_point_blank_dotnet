using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EndPointBlank.AspNetCore;

/// <summary>
/// Publishes the application's route endpoints once the application has started, the way the Flask and
/// Django registrars publish their URL maps.
/// </summary>
internal sealed class EndpointRegistrar : IHostedService
{
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { "HEAD", "OPTIONS" };

    private readonly IServiceProvider _services;
    private readonly IHostApplicationLifetime? _lifetime;
    private readonly EndPointBlankAspNetCoreOptions _options;
    private CancellationTokenRegistration _registration;

    public EndpointRegistrar(IServiceProvider services, IOptions<EndPointBlankAspNetCoreOptions> options, IHostApplicationLifetime? lifetime = null)
    {
        _services = services;
        _options = options.Value;
        _lifetime = lifetime;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_options.RegisterEndpointsOnStartup && _lifetime is not null)
        {
            _registration = _lifetime.ApplicationStarted.Register(() =>
                _ = RegisterAsync(_services, _lifetime.ApplicationStopping));
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _registration.Dispose();
        return Task.CompletedTask;
    }

    internal static Task<IntakeResponse?> RegisterAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var runtime = services.GetRequiredService<EndPointBlankRuntime>();
        var sources = services.GetService<EndpointDataSource>();
        var endpoints = sources is null ? Array.Empty<EndpointDescriptor>() : Collect(sources.Endpoints);
        return runtime.Endpoints.RegisterAsync(endpoints, cancellationToken);
    }

    /// <summary>
    /// One descriptor per route pattern and method: endpoints that never match a request, HEAD and OPTIONS are
    /// skipped, an endpoint without method
    /// metadata is GET, and versions merge in declaration order without duplicates.
    /// </summary>
    internal static IReadOnlyList<EndpointDescriptor> Collect(IEnumerable<Endpoint> endpoints)
    {
        var order = new List<(string Path, string Method)>();
        var versions = new Dictionary<(string Path, string Method), List<string>>();
        foreach (var endpoint in endpoints.OfType<RouteEndpoint>())
        {
            if (endpoint.Metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching == true)
            {
                // Never matched to a request: e.g. the link-generation-only endpoint MVC adds per conventional route.
                continue;
            }

            var path = RouteEndpointPatterns.Pattern(endpoint);
            if (path is null)
            {
                continue;
            }

            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
            if (methods is null || methods.Count == 0)
            {
                methods = new[] { "GET" };
            }

            var declared = endpoint.Metadata.GetOrderedMetadata<EndPointBlankVersionsAttribute>().SelectMany(a => a.Versions);
            foreach (var method in methods.Where(m => !Skipped.Contains(m)).Select(m => m.ToUpperInvariant()))
            {
                var key = (path, method);
                if (!versions.TryGetValue(key, out var list))
                {
                    list = new List<string>();
                    versions[key] = list;
                    order.Add(key);
                }

                foreach (var version in declared.Where(v => !list.Contains(v)))
                {
                    list.Add(version);
                }
            }
        }

        return order.Select(k => new EndpointDescriptor(k.Path, k.Method, versions[k])).ToList();
    }
}
