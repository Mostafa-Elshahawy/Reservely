namespace Reservely.Notification.Worker.Domain;

public enum SendOutcome { Simulated, Transient, Permanent, Uncertain }
public sealed record SendResult(SendOutcome Outcome, string? Receipt = null);

public sealed record AttemptClaim(Guid DeliveryId, long Revision, int Ordinal, Guid Token, DateTime ExpiresUtc);
public sealed record AttemptDecision(DeliveryState State, AttemptClaim? Claim = null, DateTime? WaitUntilUtc = null);
