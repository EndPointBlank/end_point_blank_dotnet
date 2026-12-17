using System.Buffers;
using System.Text;
using System.Text.Json.Nodes;
using EndPointBlank.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Options;

namespace EndPointBlank.Tests.AspNetCore;

/// <summary>Request reporting must never fail, slow or misreport the request it observes.</summary>
public class MiddlewareRobustnessTests
{
    private static List<JsonObject> Rows(StubServer intake, string path) =>
        intake.To(path).SelectMany(c => c.Json["payload"]!.AsArray()).Select(n => n!.AsObject()).ToList();

    [Theory]
    [InlineData(3_000_000_000L)]
    [InlineData(long.MaxValue)]
    [InlineData(4_294_967_295L)]
    public async Task A_content_length_beyond_int_range_does_not_throw_while_reading_the_body(long declared)
    {
        var context = new DefaultHttpContext();
        context.Request.ContentLength = declared;
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"a\":1}"));

        var body = await HttpContextRequests.ReadBodyAsync(context, 1024, CancellationToken.None);

        Assert.Equal("{\"a\":1}", body);
        Assert.Equal(0, context.Request.Body.Position);
    }

    [Fact]
    public async Task A_huge_declared_content_length_is_still_tracked_and_served()
    {
        var intake = new StubServer();
        await using var app = await TestApp.StartAsync(
            TestApp.Filter,
            intake,
            map: a => a.MapPost("/sink", () => "ok"));

        var context = await app.GetTestServer().SendAsync(c =>
        {
            c.Request.Method = "POST";
            c.Request.Path = "/sink";
            c.Request.ContentLength = 3_000_000_000L;
            c.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"a\":1}"));
        });

        Assert.Equal(200, context.Response.StatusCode);
        await TestApp.WaitForAsync(() => intake.To("/api/application_responses").Count == 1, "the response row");
        Assert.Single(Rows(intake, "/api/application_requests"));
        Assert.Empty(intake.To("/api/application_errors"));
    }

    private static async Task<(StubServer Intake, Exception? Thrown, HttpContext Context)> InvokeAsync(
        Func<HttpContext, CancellationTokenSource, Task> endpoint,
        bool captureResponseBody = true)
    {
        var intake = new StubServer();
        var runtime = TestRuntime.Create(intake);
        using var aborted = new CancellationTokenSource();
        var middleware = new ReportInteractionMiddleware(
            c => endpoint(c, aborted),
            runtime,
            Options.Create(new EndPointBlankAspNetCoreOptions { CaptureResponseBody = captureResponseBody, RegisterEndpointsOnStartup = false }));
        var context = new DefaultHttpContext { RequestAborted = aborted.Token };
        context.Request.Method = "GET";
        context.Request.Path = "/thing";
        var original = new MemoryStream();
        context.Response.Body = original;

        Exception? thrown = null;
        try
        {
            await middleware.InvokeAsync(context);
        }
        catch (Exception ex)
        {
            thrown = ex;
        }

        Assert.Same(original, context.Response.Body);
        return (intake, thrown, context);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_client_disconnect_is_not_reported_as_an_application_error(bool capture)
    {
        var (intake, thrown, _) = await InvokeAsync(
            (c, aborted) =>
            {
                aborted.Cancel();
                c.RequestAborted.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            },
            capture);

        Assert.IsAssignableFrom<OperationCanceledException>(thrown);
        Assert.Empty(intake.To("/api/application_errors"));
        var row = Assert.Single(Rows(intake, "/api/application_responses"));
        Assert.NotEqual(500, row["status"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_client_disconnect_mid_handler_is_recorded_as_499_not_200()
    {
        var (intake, thrown, _) = await InvokeAsync(async (c, aborted) =>
        {
            aborted.Cancel();
            await Task.Delay(TimeSpan.FromSeconds(5), c.RequestAborted);
        });

        Assert.IsAssignableFrom<OperationCanceledException>(thrown);
        Assert.Empty(intake.To("/api/application_errors"));
        Assert.Single(Rows(intake, "/api/application_requests"));
        Assert.Equal(499, Assert.Single(Rows(intake, "/api/application_responses"))["status"]!.GetValue<int>());
    }

    /// <summary>A request body that reports a client reset part-way through, as Kestrel does.</summary>
    private sealed class ResetBody : Stream
    {
        private readonly CancellationTokenSource _aborted;

        public ResetBody(CancellationTokenSource aborted)
        {
            _aborted = aborted;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Reset();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Reset());

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.FromResult(Reset());

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Reset()
        {
            _aborted.Cancel();
            throw new IOException("The client reset the request stream.");
        }
    }

    [Fact]
    public async Task A_client_disconnect_during_the_upload_still_writes_both_rows()
    {
        var intake = new StubServer();
        var runtime = TestRuntime.Create(intake);
        using var aborted = new CancellationTokenSource();
        var handled = 0;
        var middleware = new ReportInteractionMiddleware(
            async c =>
            {
                handled++;
                await new StreamReader(c.Request.Body).ReadToEndAsync(c.RequestAborted);
            },
            runtime,
            Options.Create(new EndPointBlankAspNetCoreOptions { RegisterEndpointsOnStartup = false }));
        var context = new DefaultHttpContext { RequestAborted = aborted.Token };
        context.Request.Method = "POST";
        context.Request.Path = "/upload";
        context.Request.ContentLength = 500_000;
        context.Request.Body = new ResetBody(aborted);

        var thrown = await Record.ExceptionAsync(() => middleware.InvokeAsync(context));

        // The capture saw the abort: the handler is not run for a client that has gone.
        Assert.Null(thrown);
        Assert.Equal(0, handled);
        Assert.Empty(intake.To("/api/application_errors"));
        var request = Assert.Single(Rows(intake, "/api/application_requests"));
        Assert.Equal("/upload", request["path"]!.GetValue<string>());
        Assert.Null(request["request"]);
        Assert.Equal(499, Assert.Single(Rows(intake, "/api/application_responses"))["status"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_cancellation_without_a_client_abort_is_still_an_application_error()
    {
        var (intake, thrown, _) = await InvokeAsync((_, _) => throw new TaskCanceledException("downstream timeout"));

        Assert.IsType<TaskCanceledException>(thrown);
        Assert.Single(intake.To("/api/application_errors"));
        Assert.Equal(500, Assert.Single(Rows(intake, "/api/application_responses"))["status"]!.GetValue<int>());
    }

    [Fact]
    public async Task The_response_row_is_written_when_the_client_aborts_before_the_body_is_flushed()
    {
        var (intake, thrown, _) = await InvokeAsync(async (c, aborted) =>
        {
            c.Response.ContentType = "text/plain";
            c.Response.BodyWriter.Write(Encoding.UTF8.GetBytes("unflushed"));
            aborted.Cancel();
            await Task.CompletedTask;
        });

        Assert.Null(thrown);
        var row = Assert.Single(Rows(intake, "/api/application_responses"));
        Assert.Equal(ReportInteractionMiddleware.ClientClosedRequest, row["status"]!.GetValue<int>());
        Assert.Equal("unflushed", row["body"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_exception_with_no_exception_handler_is_reported_and_rethrown_unchanged()
    {
        var boom = new InvalidOperationException("boom");
        var (intake, thrown, _) = await InvokeAsync((c, _) =>
        {
            c.Response.BodyWriter.Write(Encoding.UTF8.GetBytes("partial"));
            throw boom;
        });

        Assert.Same(boom, thrown);
        Assert.Equal("boom", Assert.Single(Rows(intake, "/api/application_errors"))["message"]!.GetValue<string>());
        Assert.Equal(500, Assert.Single(Rows(intake, "/api/application_responses"))["status"]!.GetValue<int>());
    }

    [Fact]
    public async Task An_exception_with_no_exception_handler_reaches_the_server_and_both_rows_are_written()
    {
        var intake = new StubServer();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(TestRuntime.Create(intake));
        builder.Services.AddEndPointBlank(o => { }, o =>
        {
            o.RegisterEndpointsOnStartup = false;
            o.CaptureResponseBody = true;
        });
        await using var app = builder.Build();
        app.UseEndPointBlank();
        app.MapGet("/boom", string () => throw new InvalidOperationException("no handler"));
        await app.StartAsync();

        var client = app.GetTestClient();
        var ex = await Record.ExceptionAsync(() => client.GetAsync("/boom"));

        Assert.IsType<InvalidOperationException>(ex);
        Assert.Single(Rows(intake, "/api/application_errors"));
        Assert.Equal(500, Assert.Single(Rows(intake, "/api/application_responses"))["status"]!.GetValue<int>());
    }
}
