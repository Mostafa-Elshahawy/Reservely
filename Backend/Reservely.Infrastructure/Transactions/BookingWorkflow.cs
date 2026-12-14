using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Reservely.Reservation.Domain.Entities;
using Reservely.Reservation.Infrastructure.Persistence;
using Booking = Reservely.Reservation.Domain.Entities.Reservation;

namespace Reservely.Infrastructure.Transactions;

public sealed record BookingRequest(int FlightId, int NumberOfSeats, int? FlightClassType, decimal? ExpectedPrice);
public sealed record BookingResult(int Status, int? Id = null, string? Code = null);

public sealed class BookingWorkflow(ReservationDbContext db, InventoryClient inventory,
    TimeProvider clock, ILogger<BookingWorkflow> log)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<BookingResult> SubmitAsync(string user, Guid key, BookingRequest? request,
        int? cancelId, CancellationToken ct)
    {
        string? cabin = request?.FlightClassType switch { 0 => "economy", 1 => "business", 2 => "first_class", _ => null };
        if (key == Guid.Empty || (request == null) == (cancelId == null) || cancelId <= 0 ||
            request != null && (request.FlightId <= 0 || request.NumberOfSeats <= 0 || cabin == null ||
            request.ExpectedPrice is null or < 0 or > 9999999999999999.99m ||
            decimal.Round(request.ExpectedPrice.Value, 2) != request.ExpectedPrice))
            return new(400, Code: "invalid");

        // A unique user/key and a concurrency token on reservation status serialize competing submissions.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var existing = await db.Operations.AsNoTracking().SingleOrDefaultAsync(o => o.UserId == user && o.Key == key, ct);
            if (existing != null)
            {
                if (existing.CancelId != cancelId || request != null &&
                    (existing.FlightId != request.FlightId || existing.SeatCount != request.NumberOfSeats ||
                     existing.ClassCode != cabin || existing.ExpectedPrice != request.ExpectedPrice))
                    return new(409, Code: "key_conflict");
                return await AdvanceAsync(existing.Id, ct);
            }

            var op = new BookingOperation
            {
                UserId = user, Key = key, CreatedUtc = Now, NextAttemptUtc = Now, CancelId = cancelId,
                FlightId = request?.FlightId ?? 0, SeatCount = request?.NumberOfSeats ?? 0,
                ClassCode = cabin ?? "", ExpectedPrice = request?.ExpectedPrice ?? 0
            };
            if (cancelId.HasValue)
            {
                var booking = await db.Reservations.SingleOrDefaultAsync(r => r.Id == cancelId && r.UserId == user, ct);
                if (booking == null) Reject(op, "not_found", 404);
                else if (booking.ReservationStatus != ReservationStatus.Confirmed) Reject(op, "not_confirmed");
                else if (booking.DepartureTime <= Now.AddHours(24)) Reject(op, "cutoff");
                else
                {
                    booking.ReservationStatus = ReservationStatus.CancellationPending;
                    op.Phase = BookingPhase.Cancelling;
                    op.BookingId = booking.BookingId;
                    op.HoldId = booking.HoldId;
                }
            }
            db.Operations.Add(op);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) when (attempt == 0) { db.ChangeTracker.Clear(); continue; }
            db.ChangeTracker.Clear();
            return await AdvanceAsync(op.Id, ct);
        }
        return new(503);
    }

    public async Task RecoverAsync(CancellationToken ct)
    {
        var now = Now;
        var ids = await db.Operations.Where(o => o.Status == 0 && o.NextAttemptUtc <= now)
            .OrderBy(o => o.NextAttemptUtc).Select(o => o.Id).Take(50).ToListAsync(ct);
        foreach (var id in ids)
        {
            await AdvanceAsync(id, ct);
            db.ChangeTracker.Clear();
        }
    }

    private async Task<BookingResult> AdvanceAsync(Guid id, CancellationToken ct)
    {
        var now = Now;
        var token = Guid.NewGuid();
        var claimed = await db.Operations.Where(o => o.Id == id && o.Status == 0 && o.NextAttemptUtc <= now)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Version, token)
                .SetProperty(o => o.NextAttemptUtc, now.AddSeconds(45))
                .SetProperty(o => o.Attempts, o => o.Attempts + 1), ct);
        var op = await db.Operations.SingleAsync(o => o.Id == id, ct);
        if (op.Status != 0) return new(op.Status, op.ReservationId, op.Code);
        if (claimed == 0 || op.Version != token) return new(202);
        try
        {
            while (op.Status == 0)
            {
                var reply = await inventory.ExecuteAsync(op, ct);
                if (op.Phase == BookingPhase.Cancelling)
                {
                    if (reply.State != "released") throw new InvalidDataException("Cancellation not yet released.");
                    var booking = await db.Reservations.SingleAsync(r => r.Id == op.CancelId && r.BookingId == op.BookingId, ct);
                    booking.ReservationStatus = ReservationStatus.Cancelled;
                    booking.UpdatedAt = Now;
                    op.Status = 204;
                    op.Phase = BookingPhase.Completed;
                }
                else if (reply.State is "expired" or "released" or "rejected")
                    Reject(op, reply.Code ?? reply.State, reply.Code == "not_found" ? 404 : 409);
                else if (op.Phase == BookingPhase.PendingHold && reply.HoldId != null && reply.State is "active" or "confirmed")
                {
                    op.HoldId = reply.HoldId;
                    op.Snapshot = JsonSerializer.Serialize(reply.Snapshot);
                    op.Phase = reply.Snapshot == null || reply.UnitPrice != op.ExpectedPrice
                        ? BookingPhase.Releasing : BookingPhase.PendingConfirm;
                }
                else if (reply.State == "confirmed")
                    return await FinalizeAsync(op, ct);
                else throw new InvalidDataException("Unexpected Inventory transition.");
                await db.SaveChangesAsync(ct);
            }
            return new(op.Status, op.ReservationId, op.Code);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(e, "Pending booking operation {Id} in {Phase}, attempt {Attempt}, age {Age}",
                op.Id, op.Phase, op.Attempts, Now - op.CreatedUtc);
            db.ChangeTracker.Clear();
            var next = Now.AddSeconds(Math.Min(60, 2 * op.Attempts));
            await db.Operations.Where(o => o.Id == id && o.Version == token && o.Status == 0)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.NextAttemptUtc, next), ct);
            return new(202);
        }
    }

    private static void Reject(BookingOperation op, string code, int status = 409)
    {
        op.Status = status;
        op.Phase = BookingPhase.Rejected;
        op.Code = code;
    }

    private async Task<BookingResult> FinalizeAsync(BookingOperation op, CancellationToken ct)
    {
        var f = JsonSerializer.Deserialize<FlightSnapshot>(op.Snapshot!) ?? throw new InvalidDataException();
        var booking = new Booking
        {
            BookingId = op.BookingId, HoldId = op.HoldId!.Value, UserId = op.UserId, FlightId = op.FlightId,
            NumberOfSeats = op.SeatCount, ReservationDate = op.CreatedUtc, ReservationStatus = ReservationStatus.Confirmed,
            CabinClassCode = op.ClassCode switch { "economy" => "Economy", "business" => "Business", _ => "FirstClass" },
            PricePerSeat = op.ExpectedPrice, Airline = f.Airline, FlightNumber = f.FlightNumber,
            FlightStatusCode = f.FlightStatusCode, DepartureLounge = f.DepartureLounge, ArrivalLounge = f.ArrivalLounge,
            DepartureTime = f.DepartureTime, ArrivalTime = f.ArrivalTime,
            DepartureAirportName = f.DepartureAirportName, ArrivalAirportName = f.ArrivalAirportName,
            DepartureCity = f.DepartureCity, DepartureCountry = f.DepartureCountry,
            ArrivalCity = f.ArrivalCity, ArrivalCountry = f.ArrivalCountry
        };
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Reservations.Add(booking);
        await db.SaveChangesAsync(ct);
        op.Phase = BookingPhase.Completed;
        op.Status = 201;
        op.ReservationId = booking.Id;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(201, booking.Id);
    }
}
