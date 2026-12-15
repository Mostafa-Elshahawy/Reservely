using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Reservely.Contracts;
using Reservely.Reservation.Infrastructure.Persistence;

namespace Reservely.Messaging.IntegrationTests;

public class DispatcherTests
{
    internal sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow.AddMinutes(1);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static OutboxMessage Sample(int id = 7) => OutboxMessage.Create(nameof(ReservationConfirmedV1),
        id, 1, "test", Guid.NewGuid(), new ReservationConfirmedV1(id, 2, "u1", "AX1", DateTime.UtcNow, "confirmed"));

    private sealed class ScriptedTransport(PublishOutcome outcome) : IEventTransport
    {
        public readonly List<Claim> Sent = [];
        public Task<PublishOutcome> PublishAsync(Claim claim, CancellationToken ct)
        {
            Sent.Add(claim);
            return Task.FromResult(outcome);
        }
    }

    [Theory]
    [InlineData(PublishOutcome.Nacked)]
    [InlineData(PublishOutcome.Returned)]
    [InlineData(PublishOutcome.Unknown)]
    [InlineData(PublishOutcome.Confirmed)]
    public async Task RecordsOnlyConfirmedMessages(PublishOutcome result)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ReservationDbContext(new DbContextOptionsBuilder<ReservationDbContext>()
            .UseSqlite("Data Source=:memory:").Options);
        await db.Database.OpenConnectionAsync(ct);
        await db.Database.EnsureCreatedAsync(ct);
        var item = Sample();
        db.Add(item);
        await db.SaveChangesAsync(ct);
        var clock = new Clock();
        var store = new OutboxStore<ReservationDbContext>(db, clock);
        var transport = new ScriptedTransport(result);
        var dispatcher = new OutboxDispatcher(store, transport, NullLogger<OutboxDispatcher>.Instance);
        await dispatcher.DispatchAsync(ct);
        var saved = await db.OutboxMessages.AsNoTracking().SingleAsync(ct);
        Assert.Equal(result == PublishOutcome.Confirmed, saved.PublishedUtc.HasValue);
        Assert.Null(saved.LeaseToken);
        Assert.Equal(item.Payload, Assert.Single(transport.Sent).Payload);
        await dispatcher.DispatchAsync(ct);
        Assert.Single(transport.Sent);
        if (result == PublishOutcome.Confirmed) return;
        Assert.InRange((saved.NextAttemptUtc - clock.Now.UtcDateTime).TotalSeconds, 1, 2);
        clock.Now = clock.Now.AddSeconds(3);
        await dispatcher.DispatchAsync(ct);
        Assert.Equal(item.MessageId, transport.Sent[1].MessageId);
        Assert.Equal(item.Payload, transport.Sent[1].Payload);
    }

    [Fact]
    public async Task LeaseTakeoverFencesLateResults()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ReservationDbContext(new DbContextOptionsBuilder<ReservationDbContext>()
            .UseSqlite("Data Source=:memory:").Options);
        await db.Database.OpenConnectionAsync(ct);
        await db.Database.EnsureCreatedAsync(ct);
        var item = Sample();
        db.Add(item);
        await db.SaveChangesAsync(ct);
        var clock = new Clock();
        var store = new OutboxStore<ReservationDbContext>(db, clock);
        var late = await store.TryClaimAsync(item.MessageId, ct);
        Assert.NotNull(late);
        Assert.Null(await store.TryClaimAsync(item.MessageId, ct));
        clock.Now = clock.Now.AddSeconds(46);
        Assert.False(await store.FinishAsync(late, PublishOutcome.Confirmed, ct));
        var owner = await store.TryClaimAsync(item.MessageId, ct);
        Assert.NotNull(owner);
        Assert.True(await store.FinishAsync(owner, PublishOutcome.Confirmed, ct));
        Assert.False(await store.FinishAsync(late, PublishOutcome.Nacked, ct));
        Assert.Empty(await store.DueAsync(50, ct));
    }

    [Fact]
    public async Task BackoffDoesNotHideAnOldUnpublishedEvent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new ReservationDbContext(new DbContextOptionsBuilder<ReservationDbContext>()
            .UseSqlite("Data Source=:memory:").Options);
        await db.Database.OpenConnectionAsync(ct);
        await db.Database.EnsureCreatedAsync(ct);
        var clock = new Clock { Now = DateTimeOffset.UtcNow.AddMinutes(10) };
        var row = Sample();
        row.NextAttemptUtc = clock.Now.AddMinutes(3).UtcDateTime;
        db.Add(row);
        await db.SaveChangesAsync(ct);
        var seen = new System.Collections.Concurrent.ConcurrentQueue<(string Name, double Seconds)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meter) =>
        {
            if (instrument.Meter.Name == "Reservely.Messaging") meter.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((instrument, seconds, _, _) =>
            seen.Enqueue((instrument.Name, seconds)));
        listener.Start();
        var store = new OutboxStore<ReservationDbContext>(db, clock);
        Assert.Empty(await store.DueAsync(50, ct));
        Assert.Contains(seen, m => m.Name == "outbox.oldest.age" && m.Seconds >= 590);
        Assert.Contains(seen, m => m.Name == "outbox.due.oldest.age" && m.Seconds == 0);
    }
}
