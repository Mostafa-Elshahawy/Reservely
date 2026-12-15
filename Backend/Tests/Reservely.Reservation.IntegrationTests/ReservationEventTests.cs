using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Contracts;
using Reservely.Reservation.Domain.Entities;
using Reservely.Reservation.Infrastructure.Persistence;
using Reservely.Reservation.Infrastructure.Transactions;
using Reservely.Reservation.IntegrationTests.Infrastructure;

namespace Reservely.Reservation.IntegrationTests;

[Collection(nameof(ReservationFactory))]
public sealed class ReservationEventTests(ReservationFactory factory) : IClassFixture<ReservationFactory>
{
    private const string FailOutbox = """
        CREATE TRIGGER FailOutbox BEFORE INSERT ON ReservationOutboxMessages
        BEGIN SELECT RAISE(ABORT, 'outbox unavailable'); END
        """;
    private readonly CancellationToken ct = TestContext.Current.CancellationToken;
    private readonly DateTime departure = DateTime.UtcNow.AddDays(3);
    private readonly Guid createKey = Guid.NewGuid();

    [Fact]
    public async Task ConfirmationOutboxFailureRecoversOnce()
    {
        await factory.ResetDatabaseAsync();
        var request = new BookingRequest(await factory.SeedFlightAsync(departure), 2, 0, 125.50m);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
        var workflow = scope.ServiceProvider.GetRequiredService<BookingWorkflow>();
        await db.Database.ExecuteSqlRawAsync(FailOutbox, ct);

        Assert.Equal(202, (await workflow.SubmitAsync("owner", createKey, request, null, ct)).Status);
        var pending = await db.Operations.AsNoTracking().SingleAsync(ct);
        Assert.Equal(BookingPhase.PendingConfirm, pending.Phase);
        Assert.Equal(0, pending.Status);
        Assert.False(await db.Reservations.AnyAsync(ct));
        Assert.False(await db.OutboxMessages.AnyAsync(ct));
        Assert.Equal(18, await factory.AvailableAsync());

        await RecoverAsync(db, workflow);
        var booking = await db.Reservations.SingleAsync(ct);
        Assert.Equal(ReservationStatus.Confirmed, booking.ReservationStatus);
        Assert.Equal(new BookingResult(201, booking.Id), await workflow.SubmitAsync("owner", createKey, request, null, ct));
        await AssertEventAsync(db, pending, booking.Id, request.FlightId, 1, "ReservationConfirmedV1", "confirmed");
        Assert.Equal(18, await factory.AvailableAsync());
    }

    [Fact]
    public async Task PreexistingBookingOnlyEmitsCancellation()
    {
        await factory.ResetDatabaseAsync();
        var request = new BookingRequest(await factory.SeedFlightAsync(departure), 2, 0, 125.50m);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
        var workflow = scope.ServiceProvider.GetRequiredService<BookingWorkflow>();
        var created = await workflow.SubmitAsync("owner", createKey, request, null, ct);
        Assert.Equal(201, created.Status);
        // Simulate an existing booking whose confirmation predates the outbox.
        await db.OutboxMessages.ExecuteDeleteAsync(ct);

        Assert.Equal(created, await workflow.SubmitAsync("owner", createKey, request, null, ct));
        Assert.False(await db.OutboxMessages.AnyAsync(ct));
        var cancelKey = Guid.NewGuid();
        Assert.Equal(204, (await workflow.SubmitAsync("owner", cancelKey, null, created.Id, ct)).Status);
        var cancellation = await db.Operations.SingleAsync(o => o.Key == cancelKey, ct);
        Assert.Equal(1, await db.OutboxMessages.CountAsync(ct));
        await AssertEventAsync(db, cancellation, created.Id!.Value, request.FlightId, 2, "ReservationCancelledV1", "cancelled");
    }

    [Fact]
    public async Task CancellationOutboxFailureAfterRemoteRelease()
    {
        await factory.ResetDatabaseAsync();
        var request = new BookingRequest(await factory.SeedFlightAsync(departure), 2, 0, 125.50m);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
        var workflow = scope.ServiceProvider.GetRequiredService<BookingWorkflow>();
        var created = await workflow.SubmitAsync("owner", createKey, request, null, ct);
        Assert.Equal(201, created.Status);
        var id = created.Id!.Value;
        var cancelKey = Guid.NewGuid();
        await db.Database.ExecuteSqlRawAsync(FailOutbox, ct);

        Assert.Equal(202, (await workflow.SubmitAsync("owner", cancelKey, null, id, ct)).Status);
        var pending = await db.Operations.AsNoTracking().SingleAsync(o => o.Key == cancelKey, ct);
        Assert.Equal(BookingPhase.Cancelling, pending.Phase);
        Assert.Equal(0, pending.Status);
        Assert.Equal(ReservationStatus.CancellationPending, (await db.Reservations.AsNoTracking().SingleAsync(ct)).ReservationStatus);
        Assert.Equal(1, await db.OutboxMessages.CountAsync(ct));
        Assert.Equal(20, await factory.AvailableAsync());

        await RecoverAsync(db, workflow);
        Assert.Equal(ReservationStatus.Cancelled, (await db.Reservations.SingleAsync(ct)).ReservationStatus);
        Assert.Equal(204, (await workflow.SubmitAsync("owner", cancelKey, null, id, ct)).Status);
        Assert.Equal(created, await workflow.SubmitAsync("owner", createKey, request, null, ct));
        Assert.Equal(2, await db.OutboxMessages.CountAsync(ct));
        var create = await db.Operations.SingleAsync(o => o.Key == createKey, ct);
        Assert.Equal(create.BookingId, pending.BookingId);
        await AssertEventAsync(db, create, id, request.FlightId, 1, "ReservationConfirmedV1", "confirmed");
        await AssertEventAsync(db, pending, id, request.FlightId, 2, "ReservationCancelledV1", "cancelled");
        Assert.Equal(20, await factory.AvailableAsync());
    }

    private async Task RecoverAsync(ReservationDbContext db, BookingWorkflow workflow)
    {
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailOutbox", ct);
        await db.Operations.Where(o => o.Status == 0)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.NextAttemptUtc, DateTime.UtcNow.AddMinutes(-1)), ct);
        await workflow.RecoverAsync(ct);
    }

    private async Task AssertEventAsync(ReservationDbContext db, BookingOperation op, int id, int flightId,
        long revision, string eventType, string status)
    {
        var row = await db.OutboxMessages.SingleAsync(m => m.AggregateRevision == revision, ct);
        Assert.Equal(eventType, row.EventType);
        var envelope = EventCodec.Decode(row.Payload);
        Assert.Equal(row.MessageId, envelope.MessageId);
        Assert.Equal(eventType, envelope.EventType);
        Assert.Equal(revision, envelope.AggregateRevision);
        Assert.Equal(op.BookingId.ToString(), envelope.CorrelationId);
        Assert.Equal(op.Id, envelope.CausationId);
        Assert.Equal(id, envelope.AggregateId);
        var data = envelope.Data;
        Assert.Equal(6, data.EnumerateObject().Count());
        Assert.Equal(id, data.GetProperty("reservationId").GetInt32());
        Assert.Equal(flightId, data.GetProperty("flightId").GetInt32());
        Assert.Equal("owner", data.GetProperty("userId").GetString());
        Assert.Equal("SA200", data.GetProperty("flightNumber").GetString());
        var time = data.GetProperty("departureTimeUtc").GetDateTime();
        Assert.Equal(DateTimeKind.Utc, time.Kind);
        Assert.Equal(departure, time);
        Assert.Equal(status, data.GetProperty("status").GetString());
    }
}
