namespace Reservely.Reservation.Domain.Entities;

public enum BookingPhase { PendingHold, PendingConfirm, Releasing, Cancelling, Completed, Rejected }

public sealed class BookingOperation
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string UserId { get; init; } = null!;
    public Guid Key { get; init; }
    public Guid BookingId { get; set; } = Guid.NewGuid();
    public int? CancelId { get; init; }
    public int FlightId { get; init; }
    public int SeatCount { get; init; }
    public string ClassCode { get; init; } = "";
    public decimal ExpectedPrice { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime NextAttemptUtc { get; set; }
    public int Attempts { get; set; }
    public Guid Version { get; set; }
    public Guid? HoldId { get; set; }
    public string? Snapshot { get; set; }
    public BookingPhase Phase { get; set; }
    public int? ReservationId { get; set; }
    public int Status { get; set; }
    public string? Code { get; set; }
}
