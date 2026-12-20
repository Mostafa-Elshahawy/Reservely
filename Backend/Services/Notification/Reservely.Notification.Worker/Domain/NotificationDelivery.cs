namespace Reservely.Notification.Worker.Domain;

public enum DeliveryState { Pending, InFlight, Suppressed, Simulated, Rejected, Uncertain }
public enum Disposition { Eligible, Suppressed, Simulated, Rejected, Uncertain, Conflict }
public sealed record Registration(Guid DeliveryId, Disposition Disposition);

public sealed class NotificationDelivery
{
    public const string Email = "email";

    // This durable logical ID is also the sender's idempotency key.
    public Guid Id { get; init; } = Guid.NewGuid();
    public required int ReservationId { get; init; }
    public required long Revision { get; init; }
    public string Channel { get; init; } = Email;
    public required byte[] FactHash { get; init; }
    public DeliveryState State { get; set; }
    public string? ReasonCode { get; set; }
    public Guid? ClaimToken { get; set; }
    public DateTime? ClaimExpiresUtc { get; set; }
    public DateTime? NextAttemptUtc { get; set; }
    public string? ProviderReceipt { get; set; }

    public void Suppress(string reason)
    {
        State = DeliveryState.Suppressed;
        ReasonCode = reason;
        NextAttemptUtc = null;
    }
}

public sealed class NotificationReceipt
{
    public string Subscription { get; init; } = ReservationNotice.Queue;
    public required Guid MessageId { get; init; }
    public string Channel { get; init; } = NotificationDelivery.Email;
    public required byte[] PayloadHash { get; init; }
    public required Guid DeliveryId { get; init; }
}

public sealed class ReservationRevision
{
    public required int ReservationId { get; init; }
    public long HighestRevision { get; set; }
}

public sealed class DeliveryAttempt
{
    public required Guid DeliveryId { get; init; }
    public required int Ordinal { get; init; }
    public required DateTime StartedUtc { get; init; }
    public DateTime? FinishedUtc { get; set; }
    public required string Outcome { get; set; }
    public string? ReasonCode { get; set; }
}
