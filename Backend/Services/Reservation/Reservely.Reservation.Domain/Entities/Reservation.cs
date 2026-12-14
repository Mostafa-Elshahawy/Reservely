using System.ComponentModel.DataAnnotations.Schema;

namespace Reservely.Reservation.Domain.Entities;

public class Reservation
{
    public Guid BookingId { get; init; }
    public Guid HoldId { get; init; }
    public int Id { get; set; }
    public string UserId { get; init; } = default!;
    public int NumberOfSeats { get; init; }
    public DateTime ReservationDate { get; init; } = DateTime.UtcNow;
    public ReservationStatus ReservationStatus { get; private set; }
    public int FlightId { get; init; }
    public string CabinClassCode { get; init; } = default!;

    [Column(TypeName = "decimal(18, 2)")]
    public decimal PricePerSeat { get; init; }

    public string Airline { get; init; } = default!;
    public string FlightNumber { get; init; } = default!;
    public string FlightStatusCode { get; init; } = default!;
    public int DepartureLounge { get; init; }
    public int ArrivalLounge { get; init; }
    public DateTime DepartureTime { get; init; }
    public DateTime ArrivalTime { get; init; }
    public string DepartureAirportName { get; init; } = default!;
    public string ArrivalAirportName { get; init; } = default!;
    public string DepartureCity { get; init; } = default!;
    public string DepartureCountry { get; init; } = default!;
    public string ArrivalCity { get; init; } = default!;
    public string ArrivalCountry { get; init; } = default!;
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; private set; }

    public void Confirm()
    {
        if (ReservationStatus != ReservationStatus.Pending || BookingId == Guid.Empty || HoldId == Guid.Empty)
            throw new InvalidOperationException("Confirmation requires an allocated booking.");
        ReservationStatus = ReservationStatus.Confirmed;
    }

    public string? RequestCancellation(DateTime now)
    {
        if (ReservationStatus != ReservationStatus.Confirmed) return "not_confirmed";
        if (DepartureTime <= now.AddHours(24)) return "cutoff";
        ReservationStatus = ReservationStatus.CancellationPending;
        return null;
    }

    public void FinishCancellation(DateTime now)
    {
        if (ReservationStatus != ReservationStatus.CancellationPending)
            throw new InvalidOperationException("Cancellation was not accepted.");
        ReservationStatus = ReservationStatus.Cancelled;
        UpdatedAt = now;
    }
}

public enum ReservationStatus
{
    Pending,
    Confirmed,
    Cancelled,
    CancellationPending
}
