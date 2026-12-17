using EndPointBlank.Internal;
using EndPointBlank.Reporting;
using EndPointBlank.Tokens;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EndPointBlank;

/// <summary>
/// One configured instance of the runtime SDK: its options, its connection to intake, its token and
/// authorization caches, and the reporters. Thread-safe; build one per process and share it (the ASP.NET
/// Core integration registers one as a singleton), or use <see cref="EndPointBlankSdk.Current"/>.
/// </summary>
public sealed class EndPointBlankRuntime : IAsyncDisposable, IDisposable
{
    private readonly IntakeHttp _http;
    private readonly ReportSender _sender;
    private EndPointBlankOptions _options;

    /// <summary>Creates a runtime.</summary>
    /// <param name="options">The settings. Read at call time, so later changes to this instance take effect.</param>
    /// <param name="loggerFactory">Where the SDK logs its own failures; nothing by default.</param>
    /// <param name="intakeHandler">The handler intake calls are sent through (a proxy or a test stub); a pooled <see cref="SocketsHttpHandler"/> by default.</param>
    /// <param name="timeProvider">The clock for caches and timestamps; the system clock by default.</param>
    public EndPointBlankRuntime(
        EndPointBlankOptions? options = null,
        ILoggerFactory? loggerFactory = null,
        HttpMessageHandler? intakeHandler = null,
        TimeProvider? timeProvider = null)
    {
        _options = options ?? new EndPointBlankOptions();
        var factory = loggerFactory ?? NullLoggerFactory.Instance;
        var time = timeProvider ?? TimeProvider.System;
        EndPointBlankOptions Current() => Volatile.Read(ref _options);

        _http = new IntakeHttp(intakeHandler, factory.CreateLogger("EndPointBlank.Http"));
        _sender = new ReportSender(Current, _http, factory.CreateLogger("EndPointBlank.Reporting"));
        AccessTokens = new AccessTokens(Current, _http, factory.CreateLogger("EndPointBlank.AccessTokens"), time);
        Authorization = new Authorization(AccessTokens);
        AuthenticationCache = new AuthenticationCache(Current, time);
        Authorizer = new IntakeAuthorizer(Current, _http, AuthenticationCache, factory.CreateLogger("EndPointBlank.Authorize"));
        Endpoints = new EndpointRegistration(Current, _http, factory.CreateLogger("EndPointBlank.EndpointUpdate"));
        var reportLogger = factory.CreateLogger("EndPointBlank.Writers");
        Requests = new RequestReporter(Current, _sender, reportLogger, time);
        Responses = new ResponseReporter(Current, _sender, reportLogger, time);
        Errors = new ErrorReporter(Current, _sender, reportLogger, time);
        Logs = new LogReporter(Current, _sender, reportLogger, time);
    }

    /// <summary>The settings in effect.</summary>
    public EndPointBlankOptions Options => Volatile.Read(ref _options);

    /// <summary>Outbound authorization: <c>Bearer</c> headers for calls to providers.</summary>
    public Authorization Authorization { get; }

    /// <summary>The access tokens held for providers.</summary>
    public AccessTokens AccessTokens { get; }

    /// <summary>The authorization cache.</summary>
    public AuthenticationCache AuthenticationCache { get; }

    /// <summary>Inbound authorization and authentication against intake.</summary>
    public IntakeAuthorizer Authorizer { get; }

    /// <summary>Endpoint registration.</summary>
    public EndpointRegistration Endpoints { get; }

    /// <summary>Request records.</summary>
    public RequestReporter Requests { get; }

    /// <summary>Response records.</summary>
    public ResponseReporter Responses { get; }

    /// <summary>Application error reports.</summary>
    public ErrorReporter Errors { get; }

    /// <summary>Application log entries.</summary>
    public LogReporter Logs { get; }

    /// <summary>Replaces the delay between intake retries. For tests.</summary>
    internal Func<TimeSpan, CancellationToken, Task> IntakeRetryDelay
    {
        get => _http.Delay;
        set => _http.Delay = value;
    }

    /// <summary>
    /// Changes settings atomically: <paramref name="configure"/> runs against a copy, and the copy replaces
    /// the current settings only if it completes. A setter that throws leaves every setting as it was.
    /// </summary>
    /// <param name="configure">The change.</param>
    public void Configure(Action<EndPointBlankOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var copy = Options.Clone();
        configure(copy);
        Volatile.Write(ref _options, copy);
    }

    /// <summary>Waits until every queued report (<see cref="LogMode.Delayed"/>) has been sent.</summary>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>A task that completes when the queues are empty.</returns>
    public Task FlushAsync(CancellationToken cancellationToken = default) => _sender.FlushAsync(cancellationToken);

    /// <summary>
    /// Waits until every queued report is sent, for no longer than <see cref="EndPointBlankOptions.ShutdownTimeout"/>
    /// (or <paramref name="cancellationToken"/>). That budget is shared with <see cref="DisposeAsync"/>, which then
    /// waits only for what is left of it, so flushing and disposing together stay within one ShutdownTimeout.
    /// </summary>
    /// <param name="cancellationToken">Stops waiting early, e.g. the host's own shutdown token.</param>
    /// <returns>A task that completes when the queues are empty or the budget ran out; it never throws on timeout.</returns>
    internal async Task FlushForShutdownAsync(CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(_sender.BeginShutdown());
        try
        {
            await _sender.FlushAsync(budget.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested)
        {
            // Out of time: DisposeAsync cancels the sends in flight and drops the rest.
        }
    }

    /// <summary>
    /// Sends what is queued (<see cref="LogMode.Delayed"/>) for at most
    /// <see cref="EndPointBlankOptions.ShutdownTimeout"/>, then cancels the sends in flight, drops the rest, stops
    /// the workers and releases the HTTP connection pool. Reports written afterwards are dropped.
    /// </summary>
    /// <returns>A task that completes when done.</returns>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await _sender.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _http.Dispose();
        }
    }

    /// <summary>
    /// Stops at once without blocking: queued reports are dropped and sends in flight cancelled. Call
    /// <see cref="FlushAsync"/> or <see cref="DisposeAsync"/> first to send what is queued.
    /// </summary>
    public void Dispose()
    {
        _sender.Dispose();
        _http.Dispose();
    }
}
