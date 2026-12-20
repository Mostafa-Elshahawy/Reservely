using Microsoft.EntityFrameworkCore;
using Reservely.Notification.IntegrationTests.Infrastructure;
using Reservely.Notification.Worker.Delivery;
using Reservely.Notification.Worker.Domain;
using Reservely.Reservation.Domain.Entities;
using static Reservely.Notification.Worker.Domain.SendOutcome;

namespace Reservely.Notification.IntegrationTests;

public sealed class LiveNotificationTests
{
    [NotificationFact]
    public async Task DuplicateAcrossWorkers()
    {
        await using var cluster = new NotificationCluster();
        await cluster.StartAsync(workers: 2, pairDeliveries: true);
        var original = await cluster.PublishAsync(101);
        await cluster.PublishAsync(original);
        await cluster.FenceAsync(2);
        var delivery = await cluster.VerifyAsync(101, DeliveryState.Simulated, Simulated);
        Assert.Equal("ci-accepted", delivery.ProviderReceipt);
        Assert.Equal(delivery.Id, Assert.Single(cluster.Calls).DeliveryKey);
        Assert.Equal(2, cluster.Intake.Select(i => i.Value).Distinct().Count());
        Assert.Equal(1, await cluster.Db.Receipts.CountAsync(r => r.DeliveryId == delivery.Id, cluster.Token));
    }

    [NotificationFact]
    public async Task CancellationWins()
    {
        await using var cluster = new NotificationCluster(Simulated, Transient, Simulated);
        await cluster.StartAsync(workers: 2, holdRetry: true);
        await cluster.PublishAsync(102, cancelled: true);
        await cluster.WaitForSettlementsAsync(1);
        await cluster.PublishAsync(102);
        await cluster.WaitForSettlementsAsync(2);
        var confirmation = await cluster.PublishAsync(103);
        try
        {
            await cluster.Retry.WaitAsync(cluster.Token);
            var cancellation = await cluster.PublishAsync(103, cancelled: true);
            await cluster.WaitForSettlementsAsync(3);
            Assert.NotEqual(cluster.Intake.Single(i => i.Key == confirmation.MessageId).Value,
                cluster.Intake.Single(i => i.Key == cancellation.MessageId).Value);
        }
        finally { cluster.ResumeRetry(); }
        await cluster.FenceAsync(4);
        await cluster.VerifyAsync(102, DeliveryState.Suppressed);
        await cluster.VerifyAsync(103, DeliveryState.Suppressed, Transient);
        Assert.Equal([NoticeKind.Cancellation, NoticeKind.Confirmation, NoticeKind.Cancellation],
            cluster.Calls.Select(c => c.Kind));
        var cancellations = await cluster.Db.Deliveries.AsNoTracking()
            .Where(d => (d.ReservationId == 102 || d.ReservationId == 103) && d.Revision == 2)
            .OrderBy(d => d.ReservationId).ToArrayAsync(cluster.Token);
        Assert.Equal(2, cancellations.Length);
        Assert.All(cancellations, d => Assert.Equal(DeliveryState.Simulated, d.State));
        Assert.Equal(cancellations.Select(d => d.Id),
            cluster.Calls.Where(c => c.Kind == NoticeKind.Cancellation).Select(c => c.DeliveryKey));
    }

    [NotificationFact]
    public async Task TransientThenAccepted()
    {
        await using var cluster = new NotificationCluster(Transient, Transient, Simulated);
        await cluster.StartAsync();
        var original = await cluster.PublishAsync(104);
        await cluster.FenceAsync(1);
        Assert.Equal(original.MessageId, Assert.Single(cluster.Intake).Key);
        var delivery = await cluster.VerifyAsync(104, DeliveryState.Simulated, Transient, Transient, Simulated);
        Assert.Equal(Enumerable.Repeat(delivery.Id, 3), cluster.Calls.Select(c => c.DeliveryKey));
    }

    [NotificationFact]
    public async Task TerminalRejectsOriginal()
    {
        await using var cluster = new NotificationCluster(Permanent, Transient, Transient, Transient, Transient);
        await cluster.StartAsync();
        var permanent = await cluster.PublishAsync(105);
        var exhausted = await cluster.PublishAsync(106);
        await cluster.FenceAsync(0, permanent, exhausted);
        Assert.Equal("permanent", (await cluster.VerifyAsync(105, DeliveryState.Rejected, Permanent)).ReasonCode);
        Assert.Equal("exhausted", (await cluster.VerifyAsync(106, DeliveryState.Rejected,
            Transient, Transient, Transient, Transient)).ReasonCode);
    }

    [NotificationFact]
    public async Task CrashWindows()
    {
        await using var cluster = new NotificationCluster();
        await cluster.StartAsync();
        cluster.FailFinalization = true;
        var ambiguous = await cluster.PublishAsync(107);
        try
        {
            await cluster.WaitForPauseAsync(1);
            Assert.Equal(DeliveryState.InFlight, (await cluster.DeliveryAsync(107)).State);
        }
        finally { cluster.RestoreSql(); }
        await cluster.WaitForSettlementsAsync(1);
        cluster.FailAfterCommit = true;
        var committed = await cluster.PublishAsync(108);
        await cluster.FenceAsync(1, ambiguous);
        await cluster.VerifyAsync(107, DeliveryState.Uncertain, Uncertain);
        await cluster.VerifyAsync(108, DeliveryState.Simulated, Simulated);
        Assert.Equal(2, cluster.Intake.Count(x => x.Key == ambiguous.MessageId));
        Assert.Equal(2, cluster.Intake.Count(x => x.Key == committed.MessageId));
    }

    [NotificationFact]
    public async Task SqlLossPausesIntake()
    {
        await using var cluster = new NotificationCluster(Transient, Transient, Transient, Transient)
            { FailFirstDeliveryOnly = true };
        await cluster.StartAsync(holdRetry: true);
        var original = await cluster.PublishAsync(109);
        try
        {
            await cluster.Retry.WaitAsync(cluster.Token);
            cluster.BlockSql();
            cluster.ResumeRetry();
            await cluster.WaitForPauseAsync(1);
            await cluster.PublishAsync(110);
            await cluster.WaitForPauseAsync(2);
            Assert.Single(cluster.Intake);
            await cluster.VerifyAsync(109, DeliveryState.Pending, Transient);
        }
        finally
        {
            cluster.RestoreSql();
            cluster.ResumeRetry();
        }
        await cluster.FenceAsync(1, original);
        Assert.Equal(2, cluster.Intake.Count(i => i.Key == original.MessageId));
        await cluster.VerifyAsync(109, DeliveryState.Rejected, Transient, Transient, Transient, Transient);
        await cluster.VerifyAsync(110, DeliveryState.Simulated, Simulated);
    }

    [NotificationFact]
    public async Task BookingUnaffected()
    {
        await using var cluster = new NotificationCluster(Permanent);
        var (id, original) = await cluster.BookAsync();
        await cluster.StartAsync();
        await cluster.PublishAsync(original);
        await cluster.FenceAsync(0, original);
        await cluster.VerifyAsync(id, DeliveryState.Rejected, Permanent);
        await using var db = cluster.Reservations();
        var booking = await db.Reservations.SingleAsync(r => r.Id == id, cluster.Token);
        Assert.Equal(ReservationStatus.Confirmed, booking.ReservationStatus);
        Assert.Equal("ci-owner", booking.UserId);
        Assert.Equal(125.50m, booking.PricePerSeat);
    }
}
