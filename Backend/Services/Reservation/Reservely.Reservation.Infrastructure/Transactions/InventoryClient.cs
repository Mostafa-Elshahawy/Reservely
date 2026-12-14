using System.Net;
using System.Net.Http.Json;
using Reservely.Reservation.Domain.Entities;

namespace Reservely.Reservation.Infrastructure.Transactions;

internal sealed record FlightSnapshot(string Airline, string FlightNumber, string FlightStatusCode,
    int DepartureLounge, int ArrivalLounge, DateTime DepartureTime, DateTime ArrivalTime,
    string DepartureAirportName, string ArrivalAirportName, string DepartureCity, string DepartureCountry,
    string ArrivalCity, string ArrivalCountry);

internal sealed record HoldReply(string State, string? Code, Guid ReservationId, Guid? HoldId,
    DateTime? ExpiresAtUtc, decimal? UnitPrice, FlightSnapshot? Snapshot);

public sealed class InventoryClient(HttpClient http)
{
    private const string Holds = "internal/inventory/holds";

    internal async Task<HoldReply?> LookupAsync(BookingOperation op, CancellationToken ct)
    {
        using var response = await http.GetAsync($"{Holds}/by-reservation/{op.BookingId}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            if (op.Phase == BookingPhase.PendingHold) return null;
            throw new InvalidDataException("Inventory lost a known hold.");
        }
        response.EnsureSuccessStatusCode();
        return await ReadAsync(response, op, true, ct);
    }

    internal async Task<HoldReply> ExecuteAsync(BookingOperation op, CancellationToken ct)
    {
        using var response = op.Phase switch
        {
            BookingPhase.PendingHold => await http.PostAsJsonAsync(Holds, new
            {
                reservationId = op.BookingId, op.FlightId, op.ClassCode, op.SeatCount, op.ExpectedPrice,
                acceptBeforeUtc = DateTime.SpecifyKind(op.CreatedUtc.AddMinutes(5), DateTimeKind.Utc)
            }, ct),
            BookingPhase.PendingConfirm => await http.PostAsJsonAsync($"{Holds}/{op.HoldId}/confirm",
                new { reservationId = op.BookingId }, ct),
            BookingPhase.Cancelling or BookingPhase.Releasing => await http.PostAsJsonAsync($"{Holds}/{op.HoldId}/release",
                new { reservationId = op.BookingId, reason = op.CancelId == null ? "abandonment" : "cancellation" }, ct),
            _ => throw new InvalidOperationException("Unexpected booking phase.")
        };
        return await ReadAsync(response, op, false, ct);
    }

    private static async Task<HoldReply> ReadAsync(HttpResponseMessage response, BookingOperation op, bool lookup, CancellationToken ct)
    {
        if (response.StatusCode is not (HttpStatusCode.Conflict or HttpStatusCode.NotFound))
            response.EnsureSuccessStatusCode();
        var reply = await response.Content.ReadFromJsonAsync<HoldReply>(ct);
        if (reply == null || reply.ReservationId != op.BookingId ||
            (op.HoldId.HasValue && op.HoldId != reply.HoldId))
            throw new InvalidDataException("Inventory response did not match the booking.");
        if (reply.State != "rejected" && (reply.HoldId == null || reply.HoldId == Guid.Empty))
            throw new InvalidDataException("Missing hold identity.");
        if (!MatchesContract(response.StatusCode, reply, lookup ? null : op.Phase))
            throw new InvalidDataException("Inventory status and outcome disagree.");
        return reply;
    }

    // Lookup returns 200 even for a stored business rejection. Commands encode the outcome in HTTP too.
    private static bool MatchesContract(HttpStatusCode status, HoldReply reply, BookingPhase? command)
    {
        if (reply.State == "rejected")
        {
            if (reply.HoldId != null || reply.Code == null) return false;
            var rejection = reply.Code == "not_found" ? HttpStatusCode.NotFound : HttpStatusCode.Conflict;
            return command == null ? status == HttpStatusCode.OK :
                command == BookingPhase.PendingHold && status == rejection;
        }
        if (command == BookingPhase.PendingConfirm && reply.State is "expired" or "released")
            return status == HttpStatusCode.Conflict && reply.Code == reply.State;
        if (reply.Code != null) return false;
        if (status == HttpStatusCode.Created)
            return command == BookingPhase.PendingHold && reply.State == "active";
        if (status != HttpStatusCode.OK) return false;
        return command switch
        {
            null or BookingPhase.PendingHold => reply.State is "active" or "confirmed" or "expired" or "released",
            BookingPhase.PendingConfirm => reply.State == "confirmed",
            BookingPhase.Releasing => reply.State is "released" or "expired",
            BookingPhase.Cancelling => reply.State == "released",
            _ => false
        };
    }
}
