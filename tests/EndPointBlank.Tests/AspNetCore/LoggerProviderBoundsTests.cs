using EndPointBlank.AspNetCore;
using Microsoft.Extensions.Logging;

namespace EndPointBlank.Tests.AspNetCore;

/// <summary>The ILogger provider must stay bounded when the log plane is slow or down.</summary>
public class LoggerProviderBoundsTests
{
    [Fact]
    public async Task With_intake_down_in_direct_mode_sends_in_flight_stay_bounded_by_the_worker_count()
    {
        var intake = new HangingServer();
        await using var runtime = new EndPointBlankRuntime(
            TestRuntime.Options(o =>
            {
                o.LogMode = LogMode.Direct;
                o.WorkerCount = 2;
                o.ShutdownTimeout = TimeSpan.FromMilliseconds(100);
            }),
            intakeHandler: intake);
        using var provider = new EndPointBlankLoggerProvider(runtime);
        var logger = provider.CreateLogger("Students");

        for (var i = 0; i < 2000; i++)
        {
            logger.LogWarning("line {Number}", i);
        }

        await TestApp.WaitForAsync(() => intake.Calls >= 2, "the workers to start sending");
        await Task.Delay(200);

        Assert.Equal(2, intake.MaxInFlight);
    }

    [Fact]
    public async Task Entries_are_stamped_with_the_request_they_were_logged_in()
    {
        var intake = new StubServer();
        var runtime = TestRuntime.Create(intake);
        using var provider = new EndPointBlankLoggerProvider(runtime);
        var logger = provider.CreateLogger("Students");

        using (RequestStore.Begin(TestRuntime.Request(path: "/students/9", headers: new Dictionary<string, string> { ["X-Request-Id"] = "req-9" })))
        {
            logger.LogInformation("inside");
        }

        await runtime.FlushAsync().WaitAsync(TimeSpan.FromSeconds(10));
        var row = intake.To("/api/application_logs").SelectMany(c => c.Json["payload"]!.AsArray()).Single()!;
        Assert.Equal("req-9", row["uuid"]!.GetValue<string>());
        Assert.Equal("/students/9", row["stamped_path"]!.GetValue<string>());
    }
}
