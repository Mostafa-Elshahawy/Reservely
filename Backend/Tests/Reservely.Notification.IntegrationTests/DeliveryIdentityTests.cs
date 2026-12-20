using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Reservely.Contracts;
using Reservely.Notification.IntegrationTests.Infrastructure;
using Reservely.Notification.Worker.Domain;
using Reservely.Notification.Worker.Persistence;
using static Reservely.Notification.IntegrationTests.Infrastructure.NoticeFixture;

namespace Reservely.Notification.IntegrationTests;

public sealed class DeliveryIdentityTests : IDisposable
{
    private readonly NotificationDatabase database = new();

    private Task<Registration> Register(EventEnvelope<JsonElement> message) =>
        new DeliveryStore(database).RegisterAsync(ReservationNotice.Parse(Queue, message),
            SHA256.HashData(EventCodec.Encode(message)), Now, TestContext.Current.CancellationToken);

    [Fact]
    public async Task ReplaysIdenticalBytesAndRejectsChangedBytesOrReservationWithoutMutation()
    {
        var message = Message();
        var first = await Register(message);
        Assert.Equal(first, await Register(message));
        Assert.Equal(Disposition.Conflict, (await Register(message with { CorrelationId = "changed" })).Disposition);
        Assert.Equal(Disposition.Conflict, (await Register(Message(true, 43) with { MessageId = message.MessageId })).Disposition);
        Assert.Equal(Disposition.Conflict, (await Register(Message(true) with { MessageId = message.MessageId })).Disposition);
        Assert.Equal(first, await Register(message));

        using var db = database.CreateDbContext();
        Assert.Equal(1, Assert.Single(db.ReservationRevisions).HighestRevision);
        Assert.Equal("email", Assert.Single(db.Deliveries).Channel);
        var receipt = Assert.Single(db.Receipts);
        Assert.Equal(first.DeliveryId, receipt.DeliveryId);
        Assert.Equal(SHA256.HashData(EventCodec.Encode(message)), receipt.PayloadHash);
    }

    [Theory]
    [InlineData(-1, Disposition.Suppressed)]
    [InlineData(0, Disposition.Eligible)]
    [InlineData(1, Disposition.Eligible)]
    public async Task AlternateIdsKeepFirstDecisionAcrossCutoffAndRejectChangedFacts(int ticks, Disposition expected)
    {
        var first = await Register(Message() with { OccurredAtUtc = Now.AddTicks(ticks) });
        Assert.Equal(expected, first.Disposition);
        Assert.Equal(first, await Register(Message() with { OccurredAtUtc = Now.AddTicks(ticks < 0 ? 1 : -1) }));
        Assert.Equal(Disposition.Conflict, (await Register(Message(userId: "other"))).Disposition);

        using var db = database.CreateDbContext();
        Assert.Equal(first.DeliveryId, Assert.Single(db.Deliveries).Id);
        Assert.Equal(2, db.Receipts.Count());
    }

    [Theory]
    [InlineData(-1, Disposition.Suppressed)]
    [InlineData(0, Disposition.Eligible)]
    public async Task CancellationFencesEvenWhenSuppressed(int ticks, Disposition expected)
    {
        Assert.Equal(expected, (await Register(Message(true) with { OccurredAtUtc = Now.AddTicks(ticks) })).Disposition);
        Assert.Equal(Disposition.Suppressed, (await Register(Message())).Disposition);
        using var db = database.CreateDbContext();
        Assert.Equal(2, Assert.Single(db.ReservationRevisions).HighestRevision);
    }

    [Theory]
    [InlineData(DeliveryState.Pending, Disposition.Suppressed)]
    [InlineData(DeliveryState.InFlight, Disposition.Eligible)]
    [InlineData(DeliveryState.Simulated, Disposition.Simulated)]
    [InlineData(DeliveryState.Rejected, Disposition.Rejected)]
    [InlineData(DeliveryState.Uncertain, Disposition.Uncertain)]
    public async Task CancellationOnlySuppressesPendingWork(DeliveryState state, Disposition expected)
    {
        var confirmation = Message();
        var first = await Register(confirmation);
        using (var db = database.CreateDbContext())
        {
            var delivery = Assert.Single(db.Deliveries);
            delivery.State = state;
            if (state == DeliveryState.Pending) delivery.NextAttemptUtc = Now.AddSeconds(2);
            db.SaveChanges();
        }
        await Register(Message(true));
        Assert.Equal(new Registration(first.DeliveryId, expected), await Register(confirmation));
        using var check = database.CreateDbContext();
        var saved = check.Deliveries.Single(d => d.Revision == 1);
        Assert.Equal(state == DeliveryState.Pending ? DeliveryState.Suppressed : state, saved.State);
        Assert.Null(saved.NextAttemptUtc);
    }

    [Fact]
    public void SchemaContainsOnlyNotificationMetadata()
    {
        using var db = database.CreateDbContext();
        var entities = db.Model.GetEntityTypes().ToArray();
        Assert.Equal(["Attempts", "Deliveries", "Receipts", "ReservationRevisions"],
            entities.Select(e => e.GetTableName()).Order());
        Assert.All(entities, entity =>
        {
            Assert.Equal("notification", entity.GetSchema());
            Assert.DoesNotContain(entity.GetProperties(), p =>
                p.Name is "UserId" or "Email" or "Address" or "Body" or "Payload" or "FlightNumber" or "Secret");
        });
    }

    public void Dispose() => database.Dispose();
}
