using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using EndPointBlank.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EndPointBlank.Tests.AspNetCore;

/// <summary>
/// A client that gives up mid-upload, on real Kestrel (QA S1): <c>TestServer</c> does not reproduce Kestrel's
/// request body reader, which a cancelled capture read used to leave stuck so the handler's own read failed with
/// "Reading is already in progress" and the abort was reported as a 500 application error.
/// </summary>
public class KestrelUploadAbortTests
{
    private const int Attempts = 25;

    private static List<JsonObject> Rows(StubServer intake, string path) =>
        intake.To(path).SelectMany(c => c.Json["payload"]!.AsArray()).Select(n => n!.AsObject()).ToList();

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task An_upload_the_client_abandons_is_reported_as_499_without_an_error_every_time(bool reset, bool handlerHonoursAbort)
    {
        // Each attempt is a cold start: the first aborted upload after start was always affected.
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var intake = new StubServer();
            var handled = 0;
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton(TestRuntime.Create(intake));
            builder.Services.AddEndPointBlank(configureAspNetCore: o => o.RegisterEndpointsOnStartup = false);
            await using var app = builder.Build();
            app.UseExceptionHandler(e => e.Run(c =>
            {
                c.Response.StatusCode = 500;
                return Task.CompletedTask;
            }));
            app.UseEndPointBlank();
            app.MapPost("/upload", async (HttpContext context) =>
            {
                Interlocked.Increment(ref handled);
                var buffer = new byte[8192];
                long total = 0;
                int n;
                while ((n = await context.Request.Body.ReadAsync(buffer, handlerHonoursAbort ? context.RequestAborted : CancellationToken.None)) > 0)
                {
                    total += n;
                }

                return Results.Text("got " + total);
            });
            await app.StartAsync();
            var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());

            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, address.Port);
                var stream = client.GetStream();
                var head = Encoding.ASCII.GetBytes(
                    "POST /upload HTTP/1.1\r\nHost: localhost\r\nContent-Type: text/plain\r\nContent-Length: 200000\r\n\r\n");
                await stream.WriteAsync(head);
                await stream.WriteAsync(Encoding.ASCII.GetBytes(new string('x', 50_000)));
                await stream.FlushAsync();
                await Task.Delay(50);
                if (reset)
                {
                    client.Client.LingerState = new LingerOption(true, 0);
                }
            }

            await TestApp.WaitForAsync(() => Rows(intake, "/api/application_responses").Count > 0, "the response row");
            await app.StopAsync();

            Assert.Empty(Rows(intake, "/api/application_errors"));
            var row = Assert.Single(Rows(intake, "/api/application_responses"));
            Assert.Equal(ReportInteractionMiddleware.ClientClosedRequest, row["status"]!.GetValue<int>());
            Assert.Single(Rows(intake, "/api/application_requests"));
            Assert.Equal(0, handled);
        }
    }
}
