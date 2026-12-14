namespace Reservely.Reservation.Domain.Entities;

public enum BookingPhase { PendingHold, PendingConfirm, Releasing, Cancelling, Completed, Rejected }

public sealed class BookingOperation
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string UserId { get; init; } = null!;
    public Guid Key { get; init; }
    public Guid BookingId { get; private set; } = Guid.NewGuid();
    public int? CancelId { get; init; }
    public int FlightId { get; init; }
    public int SeatCount { get; init; }
    public string ClassCode { get; init; } = "";
    public decimal ExpectedPrice { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime NextAttemptUtc { get; set; }
    public int Attempts { get; set; }
    public Guid Version { get; set; }
    public Guid? HoldId { get; private set; }
    public string? Snapshot { get; private set; }
    public BookingPhase Phase { get; private set; }
    public int? ReservationId { get; private set; }
    public int Status { get; private set; }
    public string? Code { get; private set; }

    public void BeginCancellation(Reservation booking)
    {
        if (Phase != BookingPhase.PendingHold || CancelId != booking.Id || booking.UserId != UserId ||
            booking.ReservationStatus != ReservationStatus.CancellationPending)
            throw new InvalidOperationException("Cancellation was not accepted.");
        BookingId = booking.BookingId;
        HoldId = booking.HoldId;
        Phase = BookingPhase.Cancelling;
    }

    public void RecordHold(Guid holdId, string? snapshot)
    {
        if (Phase != BookingPhase.PendingHold || CancelId.HasValue || holdId == Guid.Empty)
            throw new InvalidOperationException("Unexpected hold.");
        HoldId = holdId;
        Snapshot = snapshot;
        Phase = snapshot == null ? BookingPhase.Releasing : BookingPhase.PendingConfirm;
    }

    public void RepairSnapshot(string snapshot)
    {
        if (Phase != BookingPhase.PendingConfirm) throw new InvalidOperationException();
        Snapshot = snapshot;
    }

    public void Complete(int? id = null)
    {
        if (id is > 0 && Phase == BookingPhase.PendingConfirm) Status = 201;
        else if (id == null && Phase == BookingPhase.Cancelling) Status = 204;
        else throw new InvalidOperationException("Unexpected completion.");
        ReservationId = id;
        Phase = BookingPhase.Completed;
    }

    public void Reject(string code, int status = 409)
    {
        if (Phase is BookingPhase.Cancelling or BookingPhase.Completed or BookingPhase.Rejected)
            throw new InvalidOperationException("Unexpected rejection.");
        Status = status;
        Phase = BookingPhase.Rejected;
        Code = code;
    }
}
