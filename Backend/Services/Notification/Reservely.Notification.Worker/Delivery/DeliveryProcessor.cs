using Reservely.Notification.Worker.Domain;
using Reservely.Notification.Worker.Persistence;

namespace Reservely.Notification.Worker.Delivery;

public enum DeliveryDecision { Simulated, Suppressed, Rejected, Uncertain }

public sealed class DeliveryProcessor(AttemptStore attempts, IEmailSender sender, TimeProvider clock)
{
    public async Task<DeliveryDecision> ProcessAsync(Guid deliveryId, CancellationToken ct)
    {
        var decision = await attempts.ClaimAsync(deliveryId, ct);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (decision.Claim is { } claim)
            {
                var result = await DispatchAsync(claim, ct);
                // Preserve the outcome even on shutdown. Failed writes leave the fenced claim for recovery.
                decision = await attempts.FinishAsync(deliveryId, claim.Token, result, CancellationToken.None);
                if (decision.State == DeliveryState.Rejected)
                    NotificationMetrics.Count(result.Outcome == SendOutcome.Transient ? "exhausted" : "permanent");
                if (decision.State == DeliveryState.Simulated)
                    NotificationMetrics.Count("simulated");
            }
            else if (decision.WaitUntilUtc is { } until)
            {
                var remaining = until - clock.GetUtcNow().UtcDateTime;
                if (remaining > TimeSpan.Zero)
                    await Task.Delay(remaining, clock, ct);
                decision = await attempts.ClaimAsync(deliveryId, ct);
            }
            else
            {
                if (decision.State == DeliveryState.Suppressed) NotificationMetrics.Count("suppressed");
                return decision.State switch
                {
                    DeliveryState.Simulated => DeliveryDecision.Simulated,
                    DeliveryState.Suppressed => DeliveryDecision.Suppressed,
                    DeliveryState.Rejected => DeliveryDecision.Rejected,
                    DeliveryState.Uncertain => DeliveryDecision.Uncertain,
                    _ => throw new InvalidOperationException("Incomplete notification decision.")
                };
            }
        }
    }

    private async Task<SendResult> DispatchAsync(AttemptClaim claim, CancellationToken ct)
    {
        var kind = claim.Revision == 1 ? NoticeKind.Confirmation : NoticeKind.Cancellation;
        var start = clock.GetTimestamp();
        var remaining = claim.ExpiresUtc - clock.GetUtcNow().UtcDateTime;
        if (remaining <= TimeSpan.Zero) return new(SendOutcome.Uncertain);
        var limit = remaining < TimeSpan.FromSeconds(5) ? remaining : TimeSpan.FromSeconds(5);
        bool Expired() => clock.GetElapsedTime(start) >= limit || clock.GetUtcNow().UtcDateTime >= claim.ExpiresUtc;
        using var timeout = new CancellationTokenSource(limit, clock);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            // Logging may block before SendAsync returns a task. Bound the invocation too.
            var token = stop.Token;
            var send = Task.Run(async () =>
            {
                token.ThrowIfCancellationRequested();
                if (Expired()) return new SendResult(SendOutcome.Uncertain);

                NotificationMetrics.Count("attempt");
                if (claim.Ordinal > 1) NotificationMetrics.Count("retry");
                if (Expired()) return new SendResult(SendOutcome.Uncertain);
                var result = await sender.SendAsync(new EmailMessage(claim.DeliveryId, kind), token);
                return Expired() ? new SendResult(SendOutcome.Uncertain) : result;
            }, token);
            return await send.WaitAsync(token);
        }
        catch (Exception)
        {
            // An interrupted call may have been accepted. Never retry or log sender details.
            return new(SendOutcome.Uncertain);
        }
    }
}
