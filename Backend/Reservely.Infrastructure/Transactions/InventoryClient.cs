using System.Net;
using System.Net.Http.Json;
using Reservely.Reservation.Domain.Entities;

namespace Reservely.Infrastructure.Transactions;

internal sealed record FlightSnapshot(string Airline, string FlightNumber, string FlightStatusCode,
    int DepartureLounge, int ArrivalLounge, DateTime DepartureTime, DateTime ArrivalTime,
    string DepartureAirportName, string ArrivalAirportName, string DepartureCity, string DepartureCountry,
    string ArrivalCity, string ArrivalCountry);

internal sealed record HoldReply(string State, string? Code, Guid ReservationId, Guid? HoldId,
    DateTime? ExpiresAtUtc, decimal? UnitPrice, FlightSnapshot? Snapshot);

public sealed class InventoryClient(HttpClient http)
{
    private const string Holds = "internal/inventory/holds";

    internal async Task<HoldReply> ExecuteAsync(BookingOperation op, CancellationToken ct)
    {
        if (op.Attempts > 1)
        {
            using var lookup = await http.GetAsync($"{Holds}/by-reservation/{op.BookingId}", ct);
            if (lookup.StatusCode != HttpStatusCode.NotFound)
            {
                var existing = await ReadAsync(lookup, op, ct);
                if (op.Phase == BookingPhase.PendingHold ||
                    (op.Phase == BookingPhase.Cancelling ? existing.State == "released" : existing.State != "active"))
                    return existing;
            }
        }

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
        return await ReadAsync(response, op, ct);
    }

    private static async Task<HoldReply> ReadAsync(HttpResponseMessage response, BookingOperation op, CancellationToken ct)
    {
        if (response.StatusCode is not (HttpStatusCode.Conflict or HttpStatusCode.NotFound))
            response.EnsureSuccessStatusCode();
        var reply = await response.Content.ReadFromJsonAsync<HoldReply>(ct);
        if (reply == null || reply.ReservationId != op.BookingId ||
            (op.HoldId.HasValue && op.HoldId != reply.HoldId))
            throw new InvalidDataException("Inventory response did not match the booking.");
        return reply;
    }
}
