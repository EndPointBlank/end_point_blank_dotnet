using System.Text.Json.Nodes;
using EndPointBlank.AspNetCore;
using EndPointBlank.Management;
using EndPointBlank.Masking;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EndPointBlank.Tests;

/// <summary>Regression tests for the smaller review findings.</summary>
public class ReviewNitTests
{
    private sealed class ListProvider : ILoggerProvider, ILogger
    {
        public List<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public void Dispose()
        {
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Lines)
            {
                Lines.Add(logLevel + " " + formatter(state, exception));
            }
        }
    }

    private static JsonObject Only(StubServer intake, string path) =>
        intake.To(path).SelectMany(c => c.Json["payload"]!.AsArray()).Select(n => n!.AsObject()).Single();

    [Fact]
    public async Task A_rule_dotnet_cannot_compile_is_warned_about_once()
    {
        var provider = new ListProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(provider));
        var intake = new StubServer();
        var rules = new[]
        {
            new MaskingRule { Target = MaskingTargets.ErrorMessage, Regex = "(?P<card>\\d{16})" },
            new MaskingRule { Target = MaskingTargets.ErrorMessage, Path = "$[?(@.x)]" },
            new MaskingRule { Target = MaskingTargets.ErrorMessage, Regex = "\\d{16}" },
        };
        await using var runtime = new EndPointBlankRuntime(TestRuntime.Options(o => o.MaskingRules = rules), factory, intake);

        await runtime.Errors.ReportAsync(new InvalidOperationException("card 4111111111111111"));
        await runtime.Errors.ReportAsync(new InvalidOperationException("again"));

        var warnings = provider.Lines.Where(l => l.Contains("masks nothing", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("(?P<card>", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("$[?(@.x)]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Masked_json_bodies_stay_readable()
    {
        var intake = new StubServer();
        var runtime = TestRuntime.Create(intake, o => o.MaskingRules = new[] { new MaskingRule { Target = MaskingTargets.ResponseBody, Path = "$.ssn" } });

        await runtime.Responses.WriteAsync(200, body: "{\"name\":\"Zoë <admin> & co+\",\"ssn\":\"1\"}");

        Assert.Equal("{\"name\":\"Zoë <admin> & co+\",\"ssn\":\"...\"}", Only(intake, "/api/application_responses")["body"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_reported_path_excludes_the_path_base_as_python_excludes_script_name()
    {
        var intake = new StubServer();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(TestRuntime.Create(intake));
        builder.Services.AddEndPointBlank(configureAspNetCore: o => o.RegisterEndpointsOnStartup = false);
        await using var mounted = builder.Build();
        mounted.UsePathBase("/mounted");
        mounted.UseRouting();
        mounted.UseEndPointBlank();
        mounted.MapGet("/v2/things", () => "ok");
        await mounted.StartAsync();

        Assert.Equal("ok", await mounted.GetTestClient().GetStringAsync("/mounted/v2/things"));

        var row = Only(intake, "/api/application_requests");
        Assert.Equal("/v2/things", row["path"]!.GetValue<string>());
        Assert.Equal("2", row["endpoint_version"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(0.0)]
    public void A_non_positive_management_timeout_is_refused_at_construction(double seconds) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ManagementClient(new ManagementClientOptions
        {
            Key = "epb_mk_abc",
            Timeout = TimeSpan.FromSeconds(seconds),
        }));

    [Fact]
    public void A_negative_max_retry_wait_is_refused_at_construction() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ManagementClient(new ManagementClientOptions
        {
            Key = "epb_mk_abc",
            MaxRetryWait = TimeSpan.FromSeconds(-1),
        }));

    [Fact]
    public void An_infinite_management_timeout_is_allowed()
    {
        using var client = new ManagementClient(new ManagementClientOptions { Key = "epb_mk_abc", Timeout = Timeout.InfiniteTimeSpan });
    }
}
