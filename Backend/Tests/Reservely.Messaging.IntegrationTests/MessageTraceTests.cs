using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Reservely.Contracts;
using Reservely.Messaging.RabbitMq;
using Reservely.Reservation.Infrastructure.Persistence;

namespace Reservely.Messaging.IntegrationTests;

public sealed class MessageTraceTests
{
    [Theory]
    [InlineData(DeliveryDecision.Ack, false, "inbox.acknowledged")]
    [InlineData(DeliveryDecision.RejectToDeadLetter, false, "inbox.dead_letters")]
    [InlineData(DeliveryDecision.Ack, true, "inbox.settlement.failures")]
    [InlineData(DeliveryDecision.RejectToDeadLetter, true, "inbox.settlement.failures")]
    public async Task SettlementRecordsOnlyTheCompletedChannelOperation(DeliveryDecision decision,
        bool fails, string expected)
    {
        var parent = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(),
            ActivityTraceFlags.Recorded);
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Reservely.Messaging",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = span => { if (span.TraceId == parent.TraceId) spans.Enqueue(span); }
        };
        ActivitySource.AddActivityListener(listener);
        var counts = new ConcurrentQueue<string>();
        using var metrics = new MeterListener();
        metrics.InstrumentPublished = (instrument, meter) =>
        {
            if (instrument.Meter.Name == "Reservely.Messaging") meter.EnableMeasurementEvents(instrument);
        };
        metrics.SetMeasurementEventCallback<long>((instrument, _, _, _) =>
        {
            if (Activity.Current?.TraceId == parent.TraceId) counts.Enqueue(instrument.Name);
        });
        metrics.Start();

        var channel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new InboxDecision(decision, parent).SettleAsync(() => new ValueTask(channel.Task)).AsTask();
        Assert.Empty(counts);
        if (fails)
        {
            channel.SetException(new IOException("private channel details"));
            await Assert.ThrowsAsync<IOException>(() => pending);
        }
        else
        {
            channel.SetResult();
            await pending;
        }
        var span = Assert.Single(spans);
        Assert.Equal(parent.SpanId, span.ParentSpanId);
        Assert.Equal("settle", span.GetTagItem("messaging.operation.type"));
        Assert.Equal(fails ? ActivityStatusCode.Error : ActivityStatusCode.Unset, span.Status);
        Assert.Null(span.StatusDescription);
        Assert.Equal(expected, Assert.Single(counts));
    }

    [Fact]
    public async Task PersistedParentConnectsPublishAndRetriedProcessingWithoutChangingTheEnvelope()
    {
        var ct = TestContext.Current.CancellationToken;
        using var booking = new Activity("booking").SetIdFormat(ActivityIdFormat.W3C).Start();
        var item = DispatcherTests.Sample();
        booking.Stop();
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Reservely.Messaging",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = span => { if (span.TraceId == booking.TraceId) spans.Enqueue(span); }
        };
        ActivitySource.AddActivityListener(listener);

        await using var db = new ReservationDbContext(new DbContextOptionsBuilder<ReservationDbContext>()
            .UseSqlite("Data Source=:memory:").Options);
        await db.Database.OpenConnectionAsync(ct);
        await db.Database.EnsureCreatedAsync(ct);
        db.Add(item);
        await db.SaveChangesAsync(ct);
        var transport = new CaptureTransport();
        var dispatcher = new OutboxDispatcher(new OutboxStore<ReservationDbContext>(db, new DispatcherTests.Clock()),
            transport, NullLogger<OutboxDispatcher>.Instance);
        await dispatcher.DispatchAsync(ct);
        var claim = Assert.IsType<Claim>(transport.Sent);
        Assert.Equal(item.Payload, claim.Payload);
        var headers = RabbitConsumer.Headers(RabbitPublisher.Properties(claim));
        Assert.NotNull(headers);
        Assert.Equal(booking.Id, headers["traceParent"]);
        Assert.Equal("test", headers["correlationId"]);
        var delivery = new Delivery("notification", claim.Route, claim.Payload, headers);
        var inbox = new RetryOnce();
        await using var services = new ServiceCollection().AddSingleton<IInboxTransaction>(inbox).BuildServiceProvider();
        var consumer = new InboxConsumer(services.GetRequiredService<IServiceScopeFactory>(), (_, _) => Task.CompletedTask);
        var processed = await consumer.HandleForSettlementAsync(delivery, ct);
        Assert.Equal(DeliveryDecision.Ack, processed.Decision);
        Assert.Equal(inbox.Parent, processed.Context.SpanId);
        Assert.Equal(2, inbox.Attempts);
        Assert.Collection(spans,
            producer =>
            {
                Assert.Equal(ActivityKind.Producer, producer.Kind);
                Assert.Equal("Confirmed", producer.GetTagItem("reservely.publish.outcome"));
            },
            consumerSpan =>
            {
                Assert.Equal(ActivityKind.Consumer, consumerSpan.Kind);
                Assert.Equal(inbox.Parent, consumerSpan.SpanId);
                Assert.Equal("Ack", consumerSpan.GetTagItem("reservely.delivery.decision"));
                Assert.Equal("retry", Assert.Single(consumerSpan.Events).Name);
            });
        Assert.All(spans, span =>
        {
            Assert.Equal(booking.SpanId, span.ParentSpanId);
            Assert.Equal("rabbitmq", span.GetTagItem("messaging.system"));
            Assert.All(span.TagObjects, tag => Assert.Contains(tag.Key, new[]
            {
                "messaging.system", "messaging.operation.type", "reservely.publish.outcome", "reservely.delivery.decision"
            }));
        });

        headers["traceParent"] = $"00-{booking.TraceId}-{ActivitySpanId.CreateRandom()}-01";
        var rejected = await consumer.HandleForSettlementAsync(delivery, ct);
        Assert.Equal(DeliveryDecision.RejectToDeadLetter, rejected.Decision);
        Assert.Equal(default, rejected.Context);
        Assert.Equal(2, inbox.Attempts);
        Assert.Equal(2, spans.Count);
    }

    private sealed class CaptureTransport : IEventTransport
    {
        public Claim? Sent { get; private set; }
        public Task<PublishOutcome> PublishAsync(Claim claim, CancellationToken ct)
        {
            Sent = claim;
            return Task.FromResult(PublishOutcome.Confirmed);
        }
    }

    private sealed class RetryOnce : IInboxTransaction
    {
        public int Attempts;
        public ActivitySpanId? Parent;
        public Task<InboxResult> ApplyOnceAsync(string consumer, EventEnvelope<JsonElement> message,
            ReadOnlyMemory<byte> hash, CancellationToken ct)
        {
            if (++Attempts == 1) throw new IOException("temporary outage");
            Parent = Activity.Current?.SpanId;
            return Task.FromResult(InboxResult.Applied);
        }
    }
}
