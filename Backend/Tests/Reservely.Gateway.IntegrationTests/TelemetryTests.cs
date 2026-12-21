using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Reservely.Gateway.IntegrationTests.Infrastructure;
using Reservely.Reservation.IntegrationTests.Infrastructure;

namespace Reservely.Gateway.IntegrationTests;

[CollectionDefinition("Process-wide telemetry", DisableParallelization = true)]
public sealed class TelemetryCollection;

[Collection("Process-wide telemetry")]
public sealed class TelemetryTests
{
    [Fact]
    public async Task NoCollectorMeansNoExportProviders()
    {
        await using var factory = new ReservelyGatewayFactory(new Uri("http://127.0.0.1:1"))
            .WithWebHostBuilder(b => b.UseSetting("Telemetry:Endpoint", ""));
        Assert.Null(factory.Services.GetService<TracerProvider>());
        Assert.Null(factory.Services.GetService<MeterProvider>());
    }

    [Theory]
    [InlineData("http://user:private@localhost:4318")]
    [InlineData("https://collector.test/?token=private")]
    [InlineData("https://collector.test/v1/traces")]
    public async Task InvalidCollectorConfigurationIsRejectedWithoutEchoingSecrets(string endpoint)
    {
        await using var factory = new ReservelyGatewayFactory(new Uri("http://127.0.0.1:1"))
            .WithWebHostBuilder(b => b.UseSetting("Telemetry:Endpoint", endpoint));
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("Telemetry:Endpoint", error.Message);
        Assert.DoesNotContain("private", error.Message);
    }

    [Fact]
    public async Task CollectorFailureDoesNotBreakBookingAndPayloadsOmitPrivateData()
    {
        var ct = TestContext.Current.CancellationToken;
        var requests = new ConcurrentQueue<(string Path, string Body)>();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var receiver = builder.Build();
        receiver.MapPost("/v1/{signal}", async (HttpContext context) =>
        {
            using var buffer = new MemoryStream();
            await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);
            requests.Enqueue((context.Request.Path.Value!, Encoding.UTF8.GetString(buffer.ToArray())));
            return Results.StatusCode(503);
        });
        await receiver.StartAsync(ct);
        await using var issuer = await StubUpstream.StartAsync(ct);
        await using var backend = new ReservationFactory();
        backend.UseKestrel(0);
        await backend.InitializeAsync();
        var flightId = await backend.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        using var reservation = backend.CreateClient();
        await using var factory = new ReservelyGatewayFactory(reservation.BaseAddress!, auth: issuer.BaseAddress)
            .WithWebHostBuilder(b => b.UseSetting("Telemetry:Endpoint", receiver.Urls.Single()));
        using var client = factory.CreateClient();
        const string marker = "private-marker-1847";
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User");
        client.DefaultRequestHeaders.Add("Cookie", "session=" + marker);
        client.DefaultRequestHeaders.Add("User-Agent", marker);
        client.DefaultRequestHeaders.Add("traceparent", $"00-{ActivityTraceId.CreateRandom()}-{ActivitySpanId.CreateRandom()}-01");
        client.DefaultRequestHeaders.Add("tracestate", "vendor=" + marker);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var booking = new { flightId, numberOfSeats = 1, flightClassType = 0, expectedPrice = 125.50m };
        using var response = await client.PostAsJsonAsync("/api/reservations?q=" + marker, booking, ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var source = new ActivitySource("Reservely.Messaging");
        using (var unsafeSpan = source.StartActivity("rabbitmq process", ActivityKind.Consumer))
        {
            Assert.NotNull(unsafeSpan);
            unsafeSpan.AddEvent(new ActivityEvent("exception", tags: new() { { "exception.message", marker } }));
        }
        using (var span = source.StartActivity("rabbitmq process", ActivityKind.Consumer))
        {
            Assert.NotNull(span);
            span.SetTag("messaging.system", "rabbitmq");
            span.SetTag("unexpected", marker);
            span.SetStatus(ActivityStatusCode.Error, marker);
        }
        using var meter = new Meter("Reservely.Notification");
        meter.CreateCounter<long>("notification.events").Add(1,
            new KeyValuePair<string, object?>("outcome", "simulated"),
            new KeyValuePair<string, object?>("unsafe", marker));
        factory.Services.GetRequiredService<TracerProvider>().ForceFlush(5000);
        factory.Services.GetRequiredService<MeterProvider>().ForceFlush(5000);
        var traces = string.Concat(requests.Where(r => r.Path == "/v1/traces").Select(r => r.Body));
        var metrics = string.Concat(requests.Where(r => r.Path == "/v1/metrics").Select(r => r.Body));
        foreach (var payload in new[] { traces, metrics })
        {
            Assert.Contains("reservely.gateway", payload);
            Assert.Contains("service.instance.id", payload);
            Assert.Contains("service.version", payload);
            Assert.Contains("deployment.environment.name", payload);
            Assert.DoesNotContain(marker, payload);
            Assert.DoesNotContain(client.DefaultRequestHeaders.Authorization.Parameter!, payload);
        }
        Assert.Contains("Microsoft.AspNetCore", traces);
        Assert.Contains("System.Net.Http", traces);
        Assert.Contains("messaging.system", traces);
        Assert.Contains("http.server.request.duration", metrics);
        Assert.Contains("http.client.request.duration", metrics);
        Assert.Contains("notification.events", metrics);
        Assert.Contains("simulated", metrics);
        using var retry = await client.PostAsJsonAsync("/api/reservations", booking, ct);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal(response.Headers.Location, retry.Headers.Location);
        Assert.Equal(19, await backend.AvailableAsync());
    }
}
