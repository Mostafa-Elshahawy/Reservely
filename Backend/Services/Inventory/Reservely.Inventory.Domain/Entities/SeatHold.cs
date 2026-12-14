namespace Reservely.Inventory.Domain.Entities;

public enum HoldState { Rejected, Active, Confirmed, Released, Expired }

public sealed class SeatHold
{
    public Guid ReservationId { get; init; }
    public Guid HoldId { get; init; } = Guid.NewGuid();
    public int FlightId { get; init; }
    public FlightClassType Cabin { get; init; }
    public int SeatCount { get; init; }
    public decimal ExpectedPrice { get; init; }
    public DateTime AcceptBeforeUtc { get; init; }
    public HoldState State { get; set; }
    public string? Rejection { get; set; }
    public DateTime? ExpiresAtUtc { get; set; }
    public string? SnapshotJson { get; set; }
    public string? ReleaseReason { get; set; }
}
