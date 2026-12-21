using System.Diagnostics;

namespace Reservely.Messaging;

public sealed record Delivery(string ConsumerName, string Route, byte[] Payload, IReadOnlyDictionary<string, string> Headers);
public enum DeliveryDecision { LeaveUnacked, Ack, RejectToDeadLetter }
public enum InboxResult { Applied, Duplicate, Conflict }

internal readonly record struct InboxDecision(DeliveryDecision Decision, ActivityContext Context = default)
{
    internal async ValueTask SettleAsync(Func<ValueTask> send)
    {
        if (Decision == DeliveryDecision.LeaveUnacked) return;
        using var span = MessageTracing.StartSettlement(Context);
        span?.SetTag("reservely.delivery.decision", Decision.ToString());
        try
        {
            await send();
        }
        catch
        {
            span?.SetStatus(ActivityStatusCode.Error);
            MessagingMetrics.SettlementFailures.Add(1);
            throw;
        }

        if (Decision == DeliveryDecision.Ack) MessagingMetrics.Acknowledged.Add(1);
        else MessagingMetrics.DeadLetters.Add(1);
    }
}
