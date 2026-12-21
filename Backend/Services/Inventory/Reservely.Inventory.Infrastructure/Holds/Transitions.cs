using Microsoft.EntityFrameworkCore;
using Reservely.Inventory.Domain.Entities;
using Reservely.Inventory.Infrastructure.Messaging;

namespace Reservely.Inventory.Infrastructure.Holds;

public sealed partial class HoldStore
{
    public Task<HoldResult> TransitionAsync(Guid holdId, Guid reservationId, string action, CancellationToken ct) =>
        ApplyTransitionAsync(holdId, reservationId, action, ct);

    private async Task<HoldResult> ApplyTransitionAsync(Guid? holdId, Guid reservationId, string action, CancellationToken ct)
    {
        if (action is not ("confirm" or "abandonment" or "cancellation" or "expire"))
            return new("rejected", "invalid");

        var query = db.SeatHolds.AsNoTracking().Where(h => h.ReservationId == reservationId &&
            h.State != HoldState.Rejected);
        if (holdId is Guid id) query = query.Where(h => h.HoldId == id);
        var flightId = await query.Select(h => (int?)h.FlightId).SingleOrDefaultAsync(ct);
        if (flightId == null) return new("rejected", "not_found");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockFlightAsync(flightId.Value, ct);
        var hold = await query.SingleAsync(ct);
        var previous = hold.State;
        var now = await NowAsync(ct);
        if (previous == HoldState.Active && hold.ExpiresAtUtc <= now)
            hold.State = HoldState.Expired;
        else if (action == "confirm" && previous == HoldState.Active)
            hold.State = HoldState.Confirmed;
        else if (action == "abandonment" && previous == HoldState.Confirmed)
            return Result(hold) with { Code = "already_confirmed" };
        else if (action == "cancellation" && previous == HoldState.Active)
            return Result(hold) with { Code = "not_confirmed" };
        else if (action is "abandonment" or "cancellation" && previous is HoldState.Confirmed or HoldState.Active)
            hold.State = HoldState.Released;

        if (hold.State != previous)
        {
            var reason = hold.State switch
            {
                HoldState.Expired => "expiry",
                HoldState.Released => action,
                _ => null
            };
            var affected = await db.SeatHolds.Where(h => h.ReservationId == reservationId && h.State == previous)
                .ExecuteUpdateAsync(s => s.SetProperty(h => h.State, hold.State)
                    .SetProperty(h => h.ReleaseReason, reason), ct);
            if (affected != 1) throw new DbUpdateConcurrencyException("Hold changed during transition.");
            if (reason != null)
            {
                var restored = await db.FlightClasses.Where(c => c.FlightId == hold.FlightId && c.ClassType == hold.Cabin)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.AvailableSeats, c => c.AvailableSeats + hold.SeatCount), ct);
                if (restored != 1) throw new InvalidOperationException("Missing cabin for allocated hold.");
                await new FlightEventWriter(db).SaveAvailabilityAsync(hold, ct);
            }
        }
        await tx.CommitAsync(ct);
        if (hold.State != previous) Count(hold.State.ToString().ToLowerInvariant());
        var result = Result(hold);
        return action == "confirm" && hold.State != HoldState.Confirmed ? result with { Code = result.State } : result;
    }

    public async Task<int> ExpireAsync(CancellationToken ct)
    {
        var now = await NowAsync(ct);
        // Keep the scan covered by (State, ExpiresAtUtc, ReservationId). Looking up HoldId
        // while scanning that index can deadlock with a concurrent state change.
        var due = await db.SeatHolds.Where(h => h.State == HoldState.Active && h.ExpiresAtUtc <= now)
            .OrderBy(h => h.ExpiresAtUtc).ThenBy(h => h.ReservationId)
            .Select(h => h.ReservationId).Take(100).ToListAsync(ct);
        foreach (var reservationId in due)
            await ApplyTransitionAsync(null, reservationId, "expire", ct);
        return due.Count;
    }
}
