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
internal sealed class ReportSender : IAsyncDisposable
{
    internal const int QueueCapacity = 500;
    internal const int BatchSize = 4;

    private readonly Func<EndPointBlankOptions> _options;
    private readonly IntakeHttp _http;
    private readonly ILogger _logger;
    private readonly object _lock = new();
    private readonly Dictionary<ReportStream, DelayedQueue> _queues = new();

    public ReportSender(Func<EndPointBlankOptions> options, IntakeHttp http, ILogger logger)
    {
        _options = options;
        _http = http;
        _logger = logger;
    }

    public Task SendAsync(ReportStream stream, JsonObject payload, CancellationToken cancellationToken = default)
    {
        if (_options().LogMode == LogMode.Delayed)
        {
            Queue(stream).Enqueue(payload);
            return Task.CompletedTask;
        }

        return SendNowAsync(stream, new[] { payload }, cancellationToken);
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

    public async ValueTask DisposeAsync()
    {
        List<DelayedQueue> queues;
        lock (_lock)
        {
            queues = _queues.Values.ToList();
            _queues.Clear();
        }

        foreach (var queue in queues)
        {
            await queue.DisposeAsync().ConfigureAwait(false);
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

    private DelayedQueue Queue(ReportStream stream)
    {
        lock (_lock)
        {
            if (!_queues.TryGetValue(stream, out var queue))
            {
                queue = new DelayedQueue(this, stream, _options().WorkerCount, _logger);
                _queues[stream] = queue;
            }

            return queue;
        }
    }

    private sealed class DelayedQueue : IAsyncDisposable
    {
        private readonly ReportSender _sender;
        private readonly ReportStream _stream;
        private readonly ILogger _logger;
        private readonly Channel<JsonObject> _channel;
        private readonly Task[] _workers;
        private int _pending;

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

        public async ValueTask DisposeAsync()
        {
            _channel.Writer.TryComplete();
            await Task.WhenAll(_workers).ConfigureAwait(false);
        }

        private async Task ProcessAsync()
        {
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
                    await _sender.SendNowAsync(_stream, batch, CancellationToken.None).ConfigureAwait(false);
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
