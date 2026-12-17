using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace EndPointBlank.AspNetCore;

/// <summary>
/// Sends queued reports (<see cref="LogMode.Delayed"/>) when the host stops, within the host's own shutdown budget.
/// Whatever is still queued when that budget runs out is left to the runtime's bounded
/// <see cref="EndPointBlankRuntime.DisposeAsync"/> (<see cref="EndPointBlankOptions.ShutdownTimeout"/>).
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

        try
        {
            await runtime.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The host's shutdown budget ran out; disposal drops what is left after ShutdownTimeout.
        }
    }
}
