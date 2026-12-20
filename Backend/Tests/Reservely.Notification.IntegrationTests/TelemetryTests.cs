using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Reservely.Messaging;
using Reservely.Notification.IntegrationTests.Infrastructure;
using Reservely.Notification.Worker;
using Reservely.Notification.Worker.Consumption;
using Reservely.Notification.Worker.Delivery;
using Reservely.Notification.Worker.Domain;
using Reservely.Notification.Worker.Persistence;
using static Reservely.Notification.IntegrationTests.Infrastructure.NoticeFixture;

namespace Reservely.Notification.IntegrationTests;

[CollectionDefinition("Notification metrics", DisableParallelization = true)]
public class MetricCollection { }

[Collection("Notification metrics")]
public class TelemetryTests
{
    private static MeterListener Listen(List<string> counts)
    {
        var listener = new MeterListener();
        listener.InstrumentPublished = (i, l) =>
        {
            if (i.Meter.Name == "Reservely.Notification") l.EnableMeasurementEvents(i);
        };
        listener.SetMeasurementEventCallback<long>((i, value, tags, _) =>
        {
            Assert.Equal(1, value);
            var tag = Assert.Single(tags.ToArray());
            Assert.Equal("outcome", tag.Key);
            counts.Add((string)tag.Value!);
        });
        listener.SetMeasurementEventCallback<double>((i, value, tags, _) =>
        {
            Assert.True(tags.IsEmpty);
            counts.Add("duration");
        });
        listener.Start();
        return listener;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UncertaintyCountsOnceAcrossShutdownOrExpiryAndReplay(bool shutdown)
    {
        var counts = new List<string>();
        using var listener = Listen(counts);
        using var db = new NotificationDatabase();
        var clock = new ManualClock();
        var ct = TestContext.Current.CancellationToken;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var message = Message();
        var store = new DeliveryStore(db);
        var id = (await store.RegisterAsync(ReservationNotice.Parse(Queue, message), new byte[32], Now, ct)).DeliveryId;
        var attempts = new AttemptStore(db, clock);
        var sender = new ScriptedSender((_, token) =>
        {
            stop.Cancel();
            return Task.FromCanceled<SendResult>(token);
        });
        var processor = new DeliveryProcessor(attempts, sender, clock);
        var inbox = new NotificationInbox(store, processor, Now);
        if (shutdown)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                inbox.ApplyOnceAsync(Queue, message, new byte[32], stop.Token));
        else
        {
            await attempts.ClaimAsync(id, ct);
            clock.Advance(TimeSpan.FromSeconds(31));
            await attempts.ClaimAsync(id, ct);
        }
        Assert.Single(counts, x => x == "uncertain");
        await Assert.ThrowsAsync<InvalidDataException>(() => inbox.ApplyOnceAsync(Queue, message, new byte[32], ct));
        await processor.ProcessAsync(id, ct);
        Assert.Single(counts, x => x == "uncertain");
        Assert.Equal(shutdown ? 1 : 0, sender.Calls.Count);
    }

    [Fact]
    public async Task DecisionsDoNotCountAsSettlements()
    {
        var counts = new List<string>();
        using var listener = Listen(counts);
        using var db = new NotificationDatabase();
        var clock = new ManualClock();
        var sender = new ScriptedSender(SendOutcome.Simulated, SendOutcome.Permanent, SendOutcome.Uncertain);
        var inbox = new NotificationInbox(new(db), new(new(db, clock), sender, clock), Now);
        var message = Message();
        var ct = TestContext.Current.CancellationToken;
        await inbox.ApplyOnceAsync(Queue, message, new byte[32], ct);
        await inbox.ApplyOnceAsync(Queue, message, new byte[32], ct);
        foreach (var id in new[] { 43, 44 })
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                inbox.ApplyOnceAsync(Queue, Message(reservationId: id), new byte[32], ct));
        await inbox.ApplyOnceAsync(Queue, Message(reservationId: 45) with { OccurredAtUtc = Now.AddMinutes(-1) }, new byte[32], ct);
        Assert.Equal(5, counts.Count(x => x == "duration"));
        Assert.Equal(3, counts.Count(x => x == "attempt"));
        Assert.Equal(3, counts.Count(x => x == "ack_decision"));
        Assert.DoesNotContain("acknowledged", counts);
        foreach (var outcome in new[] { "simulated", "duplicate", "suppressed", "permanent", "uncertain" })
            Assert.Single(counts, item => item == outcome);
    }

    [Fact]
    public async Task ProviderErrorsAndCancelledCallsDoNotLeak()
    {
        var b = StartupTests.Builder();
        var capture = new Capture();
        b.Logging.AddProvider(capture);
        NotificationHost.Configure(b);
        using var host = b.Build();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Microsoft.EntityFrameworkCore.Database.Command");
        logger.LogError(new Exception("private"), "private");
        var sender = host.Services.GetRequiredService<IEmailSender>();
        var message = new EmailMessage(Guid.NewGuid(), NoticeKind.Cancellation);
        await Assert.ThrowsAsync<OperationCanceledException>(() => sender.SendAsync(message, new CancellationToken(true)));
        await sender.SendAsync(message, TestContext.Current.CancellationToken);
        Assert.Equal($"Simulated email acceptance {message.DeliveryKey} Cancellation", Assert.Single(capture.Lines));
    }

    private sealed class Capture : ILoggerProvider, ILogger
    {
        public List<string> Lines { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error,
            Func<TState, Exception?, string> format) => Lines.Add(format(state, error) + error);
    }
}
