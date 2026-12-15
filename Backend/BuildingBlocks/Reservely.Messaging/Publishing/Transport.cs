namespace Reservely.Messaging;

public sealed record Claim(Guid MessageId, Guid LeaseToken, string Route, byte[] Payload, int Attempts);
public enum PublishOutcome { Unknown, Confirmed, Returned, Nacked }

public interface IEventTransport
{
    Task<PublishOutcome> PublishAsync(Claim claim, CancellationToken ct);
}

public interface IOutboxStore
{
    Task<IReadOnlyList<Guid>> DueAsync(int limit, CancellationToken ct);
    Task<Claim?> TryClaimAsync(Guid id, CancellationToken ct);
    Task<bool> FinishAsync(Claim claim, PublishOutcome outcome, CancellationToken ct);
}
