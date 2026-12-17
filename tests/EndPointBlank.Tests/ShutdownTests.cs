using System.Diagnostics;
using System.Text.Json.Nodes;
using EndPointBlank.Internal;
using EndPointBlank.Reporting;
using Microsoft.Extensions.Logging.Abstractions;
using EndPointBlank.AspNetCore;
using EndPointBlank.Tests.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace EndPointBlank.Tests;

/// <summary>Disposing the runtime is bounded, never blocks on the network, and leaves nothing running.</summary>
public class ShutdownTests
{
    /// <summary>An intake that accepts the connection and never answers, until the request is cancelled.</summary>
    private sealed class HangingServer : HttpMessageHandler
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("unreachable");
        }
    }

    private static EndPointBlankRuntime Delayed(HttpMessageHandler intake, TimeSpan shutdown) =>
        new(TestRuntime.Options(o =>
        {
            o.LogMode = LogMode.Delayed;
            o.ShutdownTimeout = shutdown;
        }), intakeHandler: intake); // real retry pauses: shutdown must cut through them too

    private static async Task FillAsync(EndPointBlankRuntime runtime, int count)
    {
        for (var i = 0; i < count; i++)
        {
            await runtime.Logs.InfoAsync("entry " + i);
        }
    }

    [Fact]
    public async Task Dispose_async_with_intake_down_is_bounded_by_the_shutdown_timeout()
    {
        var intake = new HangingServer();
        var runtime = Delayed(intake, TimeSpan.FromMilliseconds(200));
        await FillAsync(runtime, 200);
        await TestApp.WaitForAsync(() => intake.Calls > 0, "a send in flight");

        var clock = Stopwatch.StartNew();
        await runtime.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");
    }

    [Fact]
    public async Task Sync_dispose_does_not_wait_for_queued_reports()
    {
        var intake = new HangingServer();
        var runtime = Delayed(intake, TimeSpan.FromMinutes(5));
        await FillAsync(runtime, 50);
        await TestApp.WaitForAsync(() => intake.Calls > 0, "a send in flight");

        var dispose = Task.Run(runtime.Dispose);

        await dispose.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Dispose_async_still_sends_what_is_queued_when_intake_answers()
    {
        var intake = new StubServer();
        var runtime = Delayed(intake, TimeSpan.FromSeconds(10));
        await FillAsync(runtime, 10);

        await runtime.DisposeAsync();

        Assert.Equal(10, intake.To("/api/application_logs").Sum(c => c.Json["payload"]!.AsArray().Count));
    }

    [Fact]
    public async Task Reports_sent_after_dispose_start_no_new_workers()
    {
        var intake = new StubServer();
        var options = TestRuntime.Options(o => o.LogMode = LogMode.Delayed);
        using var http = new IntakeHttp(intake, NullLogger.Instance);
        var sender = new ReportSender(() => options, http, NullLogger.Instance);
        await sender.SendAsync(ReportStream.Logs, new JsonObject { ["message"] = "before" });
        await sender.DisposeAsync();
        var before = intake.Requests.Count;

        await sender.SendAsync(ReportStream.Logs, new JsonObject { ["message"] = "after dispose" });
        await Task.Delay(200);

        Assert.Equal(1, before);
        Assert.Equal(before, intake.Requests.Count);
    }

    [Fact]
    public async Task The_host_flushes_queued_reports_when_it_stops()
    {
        var intake = new StubServer();
        var runtime = TestRuntime.Create(intake, o => o.LogMode = LogMode.Delayed);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(runtime);
        builder.Services.AddEndPointBlank(configureAspNetCore: o => o.RegisterEndpointsOnStartup = false);
        await using var app = builder.Build();
        await app.StartAsync();
        await FillAsync(runtime, 20);

        await app.StopAsync();

        Assert.Equal(20, intake.To("/api/application_logs").Sum(c => c.Json["payload"]!.AsArray().Count));
    }
}
