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

/// <summary>Host shutdown in delayed mode is bounded by ShutdownTimeout in total, not the host's own budget plus it (QA F2).</summary>
public class HostShutdownBoundTests
{
    [Fact]
    public async Task Stopping_and_disposing_the_host_with_intake_hanging_takes_about_the_shutdown_timeout()
    {
        var intake = new HangingServer();
        var runtime = new EndPointBlankRuntime(TestRuntime.Options(o =>
        {
            o.LogMode = LogMode.Delayed;
            o.ShutdownTimeout = TimeSpan.FromMilliseconds(500);
        }), intakeHandler: intake);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.Configure<Microsoft.Extensions.Hosting.HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(30));
        builder.Services.AddSingleton(runtime);
        builder.Services.AddEndPointBlank(configureAspNetCore: o => o.RegisterEndpointsOnStartup = false);
        var app = builder.Build();
        await app.StartAsync();
        for (var i = 0; i < 100; i++)
        {
            await runtime.Logs.InfoAsync("entry " + i);
        }

        await TestApp.WaitForAsync(() => intake.Calls > 0, "a send in flight");

        var clock = Stopwatch.StartNew();
        await app.StopAsync().WaitAsync(TimeSpan.FromSeconds(15));
        await app.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15));
        await runtime.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15)); // an instance registration is not disposed by the container

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"took {clock.Elapsed}");
    }
}

/// <summary>A shutdown timeout too large for a timer means "wait until sent", never a failed dispose (review N2).</summary>
public class ShutdownTimeoutRangeTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(long.MaxValue)]
    public void Infinite_or_huge_timeouts_mean_wait_until_sent(long ticks)
    {
        var options = new EndPointBlankOptions { ShutdownTimeout = ticks == -1 ? Timeout.InfiniteTimeSpan : TimeSpan.FromTicks(ticks) };

        Assert.Equal(Timeout.InfiniteTimeSpan, options.ShutdownTimeout);
    }

    [Fact]
    public void Other_negative_timeouts_still_throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new EndPointBlankOptions { ShutdownTimeout = TimeSpan.FromSeconds(-2) });
    }

    [Theory]
    [InlineData(100)]
    [InlineData(-1)]
    public async Task Dispose_async_with_a_huge_timeout_sends_what_is_queued_and_does_not_throw(int days)
    {
        var intake = new StubServer();
        var runtime = new EndPointBlankRuntime(TestRuntime.Options(o =>
        {
            o.LogMode = LogMode.Delayed;
            o.ShutdownTimeout = days < 0 ? TimeSpan.MaxValue : TimeSpan.FromDays(days);
        }), intakeHandler: intake);
        for (var i = 0; i < 5; i++)
        {
            await runtime.Logs.InfoAsync("entry " + i);
        }

        await runtime.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(5, intake.To("/api/application_logs").Sum(c => c.Json["payload"]!.AsArray().Count));
    }
}
