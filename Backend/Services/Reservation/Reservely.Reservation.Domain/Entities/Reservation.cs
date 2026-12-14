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
    public ReservationStatus ReservationStatus { get; set; }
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
    public DateTime? UpdatedAt { get; set; }
}

public enum ReservationStatus
{
    Pending,
    Confirmed,
    Cancelled,
    CancellationPending
}
