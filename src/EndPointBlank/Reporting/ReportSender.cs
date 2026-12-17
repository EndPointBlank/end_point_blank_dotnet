using System.Text.Json.Nodes;
using System.Threading.Channels;
using EndPointBlank.Internal;
using Microsoft.Extensions.Logging;

namespace EndPointBlank.Reporting;

/// <summary>The four log-plane streams.</summary>
internal enum ReportStream
{
    Requests,
    Responses,
    Errors,
    Logs,
}

/// <summary>
/// Sends report payloads to the log plane as <c>{"payload": [...]}</c>: directly, or — in
/// <see cref="LogMode.Delayed"/> — from a bounded queue (500 per stream, dropped when full) drained by
/// <see cref="EndPointBlankOptions.WorkerCount"/> workers in batches of up to four.
/// </summary>
internal sealed class ReportSender : IAsyncDisposable, IDisposable
{
    internal const int QueueCapacity = 500;
    internal const int BatchSize = 4;

    private readonly Func<EndPointBlankOptions> _options;
    private readonly IntakeHttp _http;
    private readonly ILogger _logger;
    private readonly object _lock = new();
    private readonly Dictionary<ReportStream, DelayedQueue> _queues = new();
    private bool _disposed;
    private long _shutdownDeadline; // Stopwatch timestamp; 0 until shutdown begins

    public ReportSender(Func<EndPointBlankOptions> options, IntakeHttp http, ILogger logger)
    {
        _options = options;
        _http = http;
        _logger = logger;
    }

    public Task SendAsync(ReportStream stream, JsonObject payload, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed))
        {
            // A queue created now would never be stopped, and the connection pool is gone.
            _logger.LogDebug("Report dropped: the EndPointBlank runtime is disposed");
            return Task.CompletedTask;
        }

        if (_options().LogMode == LogMode.Delayed)
        {
            Enqueue(stream, payload);
            return Task.CompletedTask;
        }

        return SendNowAsync(stream, new[] { payload }, cancellationToken);
    }

    /// <summary>Queues <paramref name="payload"/> for the background workers whatever the <see cref="LogMode"/>.</summary>
    public void Enqueue(ReportStream stream, JsonObject payload)
    {
        if (Volatile.Read(ref _disposed))
        {
            _logger.LogDebug("Report dropped: the EndPointBlank runtime is disposed");
            return;
        }

        Queue(stream)?.Enqueue(payload);
    }

    /// <summary>Waits until every queued payload has been sent (or <paramref name="cancellationToken"/> fires).</summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        List<DelayedQueue> queues;
        lock (_lock)
        {
            queues = _queues.Values.ToList();
        }

        foreach (var queue in queues)
        {
            await queue.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Starts the shutdown clock (once): from now on, flushing for shutdown and disposing share one
    /// <see cref="EndPointBlankOptions.ShutdownTimeout"/> between them.
    /// </summary>
    /// <returns>How much of the shutdown budget is left, or <see cref="Timeout.InfiniteTimeSpan"/>.</returns>
    public TimeSpan BeginShutdown()
    {
        var timeout = _options().ShutdownTimeout;
        if (timeout == Timeout.InfiniteTimeSpan)
        {
            return timeout;
        }

        var deadline = System.Diagnostics.Stopwatch.GetTimestamp()
            + (long)(timeout.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
        Interlocked.CompareExchange(ref _shutdownDeadline, deadline, 0);
        var left = System.Diagnostics.Stopwatch.GetElapsedTime(System.Diagnostics.Stopwatch.GetTimestamp(), Interlocked.Read(ref _shutdownDeadline));
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>
    /// Sends what is queued for what is left of <see cref="EndPointBlankOptions.ShutdownTimeout"/> (all of it unless
    /// a shutdown flush already started the clock), then cancels the sends in flight, drops what is left and stops
    /// the workers.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        var timeout = BeginShutdown();
        var queues = Stop();
        await Task.WhenAll(queues.Select(q => q.DrainAsync(timeout))).ConfigureAwait(false);
    }

    /// <summary>Stops every worker at once: sends in flight are cancelled and queued payloads dropped. Does not block.</summary>
    public void Dispose()
    {
        foreach (var queue in Stop())
        {
            queue.Abort();
        }
    }

    private List<DelayedQueue> Stop()
    {
        lock (_lock)
        {
            _disposed = true;
            var queues = _queues.Values.ToList();
            _queues.Clear();
            return queues;
        }
    }

    internal async Task SendNowAsync(ReportStream stream, IReadOnlyList<JsonObject> payloads, CancellationToken cancellationToken)
    {
        var options = _options();
        var url = stream switch
        {
            ReportStream.Requests => options.RequestsUrl,
            ReportStream.Responses => options.ResponsesUrl,
            ReportStream.Logs => options.LogUrl,
            _ => options.ApplicationErrorsUrl,
        };
        var body = new JsonObject { ["payload"] = new JsonArray(payloads.Select(p => (JsonNode?)p.DeepClone()).ToArray()) };
        var response = await _http.PostAsync(url, IntakeHttp.IntakeHeader(options), body, cancellationToken).ConfigureAwait(false);
        if (response is { StatusCode: > 299 })
        {
            _logger.LogWarning("Write failed: {Status} - {Body}", response.StatusCode, response.Body);
        }
    }

    private DelayedQueue? Queue(ReportStream stream)
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return null;
            }

            if (!_queues.TryGetValue(stream, out var queue))
            {
                queue = new DelayedQueue(this, stream, _options().WorkerCount, _logger);
                _queues[stream] = queue;
            }

            return queue;
        }
    }

    private sealed class DelayedQueue
    {
        private readonly ReportSender _sender;
        private readonly ReportStream _stream;
        private readonly ILogger _logger;
        private readonly Channel<JsonObject> _channel;
        private readonly CancellationTokenSource _stopping = new();
        private readonly Task[] _workers;
        private int _pending;
        private int _dropped;

        public DelayedQueue(ReportSender sender, ReportStream stream, int workerCount, ILogger logger)
        {
            _sender = sender;
            _stream = stream;
            _logger = logger;
            _channel = Channel.CreateBounded<JsonObject>(new BoundedChannelOptions(QueueCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleWriter = false,
                SingleReader = workerCount == 1,
            });
            _workers = Enumerable.Range(0, Math.Max(1, workerCount)).Select(_ => Task.Run(ProcessAsync)).ToArray();
        }

        public void Enqueue(JsonObject payload)
        {
            Interlocked.Increment(ref _pending);
            if (!_channel.Writer.TryWrite(payload))
            {
                Interlocked.Decrement(ref _pending);
                _logger.LogWarning("DelayedWriter queue full, dropping payload");
            }
        }

        public async Task FlushAsync(CancellationToken cancellationToken)
        {
            while (Volatile.Read(ref _pending) > 0)
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Lets the workers send what is queued for up to <paramref name="timeout"/>, then aborts.</summary>
        public async Task DrainAsync(TimeSpan timeout)
        {
            _channel.Writer.TryComplete();
            var all = Task.WhenAll(_workers);
            try
            {
                await all.WaitAsync(timeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Out of time: stop the workers rather than leave them running. (The timeout is always one
                // WaitAsync accepts: the ShutdownTimeout setter maps anything longer to infinite.)
                Abort();
                await all.ConfigureAwait(false);
            }
            finally
            {
                LogDropped();
                _stopping.Dispose();
            }
        }

        /// <summary>Cancels the sends in flight; the workers then drop what is queued and exit.</summary>
        public void Abort()
        {
            _channel.Writer.TryComplete();
            try
            {
                _stopping.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already drained.
            }
        }

        private void LogDropped()
        {
            var dropped = Interlocked.Exchange(ref _dropped, 0);
            if (dropped > 0)
            {
                _logger.LogWarning("DelayedWriter shut down with {Count} unsent payloads dropped", dropped);
            }
        }

        private async Task ProcessAsync()
        {
            var token = _stopping.Token;
            var reader = _channel.Reader;
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                var batch = new List<JsonObject>(BatchSize);
                while (batch.Count < BatchSize && reader.TryRead(out var payload))
                {
                    batch.Add(payload);
                }

                if (batch.Count == 0)
                {
                    continue;
                }

                try
                {
                    if (token.IsCancellationRequested)
                    {
                        Interlocked.Add(ref _dropped, batch.Count);
                        continue;
                    }

                    await _sender.SendNowAsync(_stream, batch, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    Interlocked.Add(ref _dropped, batch.Count);
                }
                catch (Exception ex)
                {
                    IntakeHttp.LogUnsent(_logger, "DelayedWriter flush", ex);
                }
                finally
                {
                    Interlocked.Add(ref _pending, -batch.Count);
                }
            }
        }
    }
}
