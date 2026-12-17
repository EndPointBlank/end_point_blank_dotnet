using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace EndPointBlank.AspNetCore;

/// <summary>
/// Sends queued reports (<see cref="LogMode.Delayed"/>) when the host stops, within
/// <see cref="EndPointBlankOptions.ShutdownTimeout"/> (and the host's own budget). Whatever is still queued when it
/// runs out is dropped by the runtime's <see cref="EndPointBlankRuntime.DisposeAsync"/>, which only waits for what is
/// left of the same ShutdownTimeout.
/// </summary>
internal sealed class ReportFlushService : IHostedService
{
    private readonly IServiceProvider _services;

    public ReportFlushService(IServiceProvider services)
    {
        _services = services;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_services.GetService<EndPointBlankRuntime>() is not { } runtime)
        {
            return;
        }

        // Bounded by ShutdownTimeout as well as the host's budget; disposal then waits only for what is left of
        // ShutdownTimeout, so the whole shutdown takes about ShutdownTimeout at most, not the host's budget plus it.
        await runtime.FlushForShutdownAsync(cancellationToken).ConfigureAwait(false);
    }
}
