using Microsoft.EntityFrameworkCore;
using Reservely.Contracts;
using Reservely.Inventory.Domain.Entities;
using Reservely.Inventory.Infrastructure.Persistence;
using Reservely.Messaging;

namespace Reservely.Inventory.Infrastructure.Messaging;

[Flags]
public enum FlightChange { None = 0, Published = 1, Edited = 2, Status = 4, Availability = 8 }

public sealed record EventContext(string CorrelationId, Guid CausationId);

public sealed class FlightEventWriter(InventoryDbContext db)
{
    public async Task SaveFlightAsync(Flight flight, FlightChange changes, CancellationToken ct)
    {
        RequireTransaction();
        flight.Revision++;
        await db.SaveChangesAsync(ct);
        var command = Guid.NewGuid();
        await RecordAsync(flight.Id, changes, new(command.ToString(), command), ct);
    }

    public async Task SaveAvailabilityAsync(SeatHold hold, CancellationToken ct)
    {
        RequireTransaction();
        await db.Flights.Where(f => f.Id == hold.FlightId)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.Revision, f => f.Revision + 1), ct);
        var cause = hold.State == HoldState.Expired ? hold.HoldId : Guid.NewGuid();
        await RecordAsync(hold.FlightId, FlightChange.Availability, new(hold.ReservationId.ToString(), cause), ct);
    }

    private async Task RecordAsync(int flightId, FlightChange changes, EventContext context, CancellationToken ct)
    {
        var snapshot = await new FlightProjection(db).LoadAsync(flightId, ct);
        void Add(string type) => db.OutboxMessages.Add(OutboxMessage.Create(type, flightId, snapshot.Revision,
            context.CorrelationId, context.CausationId, snapshot));

        if (changes.HasFlag(FlightChange.Published)) Add(nameof(FlightPublishedV1));
        if (changes.HasFlag(FlightChange.Edited)) Add(nameof(FlightUpdatedV1));
        if (changes.HasFlag(FlightChange.Status)) Add(nameof(FlightStatusChangedV1));
        if (changes.HasFlag(FlightChange.Availability)) Add(nameof(InventoryChangedV1));
        await db.SaveChangesAsync(ct);
    }

    private void RequireTransaction()
    {
        if (db.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Flight changes require a transaction.");
    }
}
