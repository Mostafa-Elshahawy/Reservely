using System.Text.Json;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Reservely.Reservation.Domain.Entities;
using Reservely.Reservation.Infrastructure.Messaging;
using Reservely.Reservation.Infrastructure.Persistence;
using Booking = Reservely.Reservation.Domain.Entities.Reservation;

namespace Reservely.Reservation.Infrastructure.Transactions;

public sealed record BookingRequest(int FlightId, int NumberOfSeats, int? FlightClassType, decimal? ExpectedPrice);
public sealed record BookingResult(int Status, int? Id = null, string? Code = null);

public sealed class BookingWorkflow(ReservationDbContext db, InventoryClient inventory,
    TimeProvider clock, ILogger<BookingWorkflow> log)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private static readonly Meter Meter = new("Reservely.Reservation");
    private static readonly Counter<long> Recovery = Meter.CreateCounter<long>("booking.recovery");
    private static readonly Counter<long> Outcomes = Meter.CreateCounter<long>("booking.committed");
    private static void Count(Counter<long> counter, string outcome) =>
        counter.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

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

            var accepted = await lease.NowAsync(ct);
            var op = new BookingOperation
            {
                UserId = user, Key = key, CreatedUtc = accepted, NextAttemptUtc = accepted, CancelId = cancelId,
                FlightId = request?.FlightId ?? 0, SeatCount = request?.NumberOfSeats ?? 0,
                ClassCode = cabin ?? "", ExpectedPrice = request?.ExpectedPrice ?? 0
            };
            if (cancelId.HasValue)
            {
                var booking = await db.Reservations.SingleOrDefaultAsync(r => r.Id == cancelId && r.UserId == user, ct);
                if (booking == null) op.Reject("not_found", 404);
                else if (booking.RequestCancellation(op.CreatedUtc) is { } reason) op.Reject(reason);
                else op.BeginCancellation(booking);
            }
            db.Operations.Add(op);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) when (attempt == 0) { db.ChangeTracker.Clear(); continue; }
            db.ChangeTracker.Clear();
            return await AdvanceAsync(op.Id, ct);
        }
        return new(503);
    }

    private readonly OperationLease lease = new(db, clock);
    private readonly ReservationEventWriter events = new(db);

    public async Task<List<Guid>> DueAsync(CancellationToken ct)
    {
        var now = await lease.NowAsync(ct);
        return await db.Operations.Where(o => o.Status == 0 && o.NextAttemptUtc <= now)
            .OrderBy(o => o.NextAttemptUtc).ThenBy(o => o.Id).Select(o => o.Id).Take(50).ToListAsync(ct);
    }

    public async Task RecoverAsync(CancellationToken ct)
    {
        foreach (var id in await DueAsync(ct)) await RecoverOneAsync(id, ct);
    }

    public async Task RecoverOneAsync(Guid id, CancellationToken ct)
    {
        try
        {
            var result = await AdvanceAsync(id, ct);
            Count(Recovery, result.Status switch
            {
                201 => "confirmed", 204 => "cancelled", 202 => "pending", _ => "rejected"
            });
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            Count(Recovery, "failure");
            log.LogWarning("Booking recovery failed for {Id} with {Reason}", id, error.GetType().Name);
        }
        finally { db.ChangeTracker.Clear(); }
    }

    private async Task<BookingResult> AdvanceAsync(Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var token = await lease.TryClaimAsync(id, ct);
        var op = await db.Operations.SingleAsync(o => o.Id == id, ct);
        if (op.Status != 0) return new(op.Status, op.ReservationId, op.Code);
        if (token == null || op.Version != token) return new(202);
        try
        {
            var lookup = op.Attempts > 1 ? await inventory.LookupAsync(op, ct) : null;
            while (op.Status == 0)
            {
                var reply = lookup ?? await inventory.ExecuteAsync(op, ct);
                var fromLookup = lookup != null;
                lookup = null;
                switch (op.Phase, reply.State)
                {
                    case (BookingPhase.Cancelling, "released"):
                        var booking = await db.Reservations.SingleAsync(r => r.Id == op.CancelId &&
                            r.BookingId == op.BookingId && r.HoldId == op.HoldId && r.UserId == op.UserId, ct);
                        await CheckpointAsync(op, ct, booking);
                        continue;
                    case (BookingPhase.Cancelling, "confirmed") when fromLookup:
                    case (BookingPhase.Releasing, "active") when fromLookup:
                        continue;
                    case (BookingPhase.PendingHold, "rejected") when reply.Code is
                        "not_found" or "unavailable" or "cutoff" or "price_changed" or "sold_out" or "request_expired":
                        op.Reject(reply.Code, reply.Code == "not_found" ? 404 : 409);
                        break;
                    case (BookingPhase.PendingHold or BookingPhase.PendingConfirm or BookingPhase.Releasing, "expired" or "released"):
                        op.Reject(reply.State);
                        break;
                    case (BookingPhase.PendingHold, "active" or "confirmed"):
                        var valid = ValidSnapshot(reply, op);
                        if (!valid && reply.State == "confirmed") throw new InvalidDataException();
                        op.RecordHold(reply.HoldId!.Value, valid ? JsonSerializer.Serialize(reply.Snapshot) : null);
                        if (reply.State == "confirmed") lookup = reply;
                        break;
                    case (BookingPhase.PendingConfirm, "active" or "confirmed"):
                        if (!ValidSnapshot(reply, op) || (reply.State == "active" && !fromLookup))
                            throw new InvalidDataException();
                        FlightSnapshot? saved;
                        try { saved = JsonSerializer.Deserialize<FlightSnapshot>(op.Snapshot ?? "null"); }
                        catch (JsonException) { saved = null; }
                        if (saved == null && fromLookup)
                        {
                            op.RepairSnapshot(JsonSerializer.Serialize(reply.Snapshot));
                            await CheckpointAsync(op, ct);
                        }
                        else if (saved != reply.Snapshot) throw new InvalidDataException();
                        if (reply.State == "confirmed") return await FinalizeAsync(op, ct);
                        continue;
                    default:
                        throw new InvalidDataException("Unexpected Inventory transition.");
                }
                await CheckpointAsync(op, ct);
            }
            return new(op.Status, op.ReservationId, op.Code);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Pending booking {Id} in {Phase}, attempt {Attempt}, age {Age}, reason {Reason}",
                op.Id, op.Phase, op.Attempts, Now - op.CreatedUtc, e.GetType().Name);
            db.ChangeTracker.Clear();
            await lease.RetryAsync(op, ct);
            var saved = await db.Operations.AsNoTracking().SingleAsync(o => o.Id == id, ct);
            return saved.Status == 0 ? new(202) : new(saved.Status, saved.ReservationId, saved.Code);
        }
    }

    private async Task CheckpointAsync(BookingOperation op, CancellationToken ct, Booking? cancellation = null)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await lease.RenewAsync(op, ct);
        if (cancellation != null)
        {
            cancellation.FinishCancellation(Now);
            op.Complete();
            events.Cancelled(op, cancellation);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (op.Status != 0) Count(Outcomes, op.Status == 204 ? "cancelled" : "rejected");
    }

    private static bool ValidSnapshot(HoldReply reply, BookingOperation op) =>
        reply.UnitPrice == op.ExpectedPrice && reply.Snapshot is { } s &&
        s.DepartureTime.Kind == DateTimeKind.Utc && s.ArrivalTime.Kind == DateTimeKind.Utc &&
        s.DepartureTime != default && s.ArrivalTime > s.DepartureTime &&
        s.DepartureLounge > 0 && s.ArrivalLounge > 0 &&
        !new[] { s.Airline, s.FlightNumber, s.FlightStatusCode, s.DepartureAirportName, s.ArrivalAirportName,
            s.DepartureCity, s.ArrivalCity, s.DepartureCountry, s.ArrivalCountry }.Any(string.IsNullOrWhiteSpace);

    private async Task<BookingResult> FinalizeAsync(BookingOperation op, CancellationToken ct)
    {
        var f = JsonSerializer.Deserialize<FlightSnapshot>(op.Snapshot!) ?? throw new InvalidDataException();
        var booking = new Booking
        {
            BookingId = op.BookingId, HoldId = op.HoldId!.Value, UserId = op.UserId, FlightId = op.FlightId,
            NumberOfSeats = op.SeatCount, ReservationDate = op.CreatedUtc,
            CabinClassCode = op.ClassCode switch { "economy" => "Economy", "business" => "Business", _ => "FirstClass" },
            PricePerSeat = op.ExpectedPrice, Airline = f.Airline, FlightNumber = f.FlightNumber,
            FlightStatusCode = f.FlightStatusCode, DepartureLounge = f.DepartureLounge, ArrivalLounge = f.ArrivalLounge,
            DepartureTime = f.DepartureTime, ArrivalTime = f.ArrivalTime,
            DepartureAirportName = f.DepartureAirportName, ArrivalAirportName = f.ArrivalAirportName,
            DepartureCity = f.DepartureCity, DepartureCountry = f.DepartureCountry,
            ArrivalCity = f.ArrivalCity, ArrivalCountry = f.ArrivalCountry
        };
        booking.Confirm();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await lease.RenewAsync(op, ct);
        db.Reservations.Add(booking);
        await db.SaveChangesAsync(ct);
        op.Complete(booking.Id);
        events.Confirmed(op, booking);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        Count(Outcomes, "confirmed");
        return new(201, booking.Id);
    }
}
