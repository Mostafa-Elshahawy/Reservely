using Microsoft.EntityFrameworkCore;
using Reservely.Notification.Worker.Domain;

namespace Reservely.Notification.Worker.Persistence;

public sealed class AttemptStore(IDbContextFactory<NotificationDbContext> factory, TimeProvider clock)
{
    private const int MaxAttempts = 4;

    public Task<AttemptDecision> ClaimAsync(Guid deliveryId, CancellationToken ct) =>
        DecideAsync(deliveryId, null, null, ct);

    public Task<AttemptDecision> FinishAsync(Guid deliveryId, Guid token, SendResult result, CancellationToken ct) =>
        DecideAsync(deliveryId, token, result, ct);

    private async Task<AttemptDecision> DecideAsync(Guid id, Guid? token, SendResult? result, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var reservationId = await db.Deliveries.AsNoTracking().Where(d => d.Id == id)
            .Select(d => d.ReservationId).SingleAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.LockReservationAsync(reservationId, ct);
        var delivery = await db.Deliveries.SingleAsync(d => d.Id == id, ct);
        if (delivery.State is not (DeliveryState.Pending or DeliveryState.InFlight))
            return new(delivery.State);

        var latest = await db.ReservationRevisions.Where(r => r.ReservationId == reservationId)
            .Select(r => r.HighestRevision).SingleAsync(ct);
        var last = await db.Attempts.Where(a => a.DeliveryId == id)
            .OrderByDescending(a => a.Ordinal).FirstOrDefaultAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var superseded = delivery.Revision < latest;
        AttemptClaim? claim = null;
        if (delivery.State == DeliveryState.InFlight)
        {
            if (last == null || last.FinishedUtc != null)
                throw new InvalidOperationException("Missing active notification attempt.");

            if (!(delivery.ClaimExpiresUtc > now))
                Complete(delivery, last, new(SendOutcome.Uncertain), now, superseded, expired: true);
            else if (token.HasValue && delivery.ClaimToken == token)
                Complete(delivery, last, result ?? new(SendOutcome.Uncertain), now, superseded);
        }
        else if (superseded)
            delivery.Suppress("superseded");
        else if (!token.HasValue && !(delivery.NextAttemptUtc > now))
        {
            int ordinal = (last?.Ordinal ?? 0) + 1;
            if (ordinal > MaxAttempts)
                throw new InvalidOperationException("Pending notification exceeded its attempt budget.");

            claim = new(id, delivery.Revision, ordinal, Guid.NewGuid(), now.AddSeconds(30));
            delivery.State = DeliveryState.InFlight;
            delivery.ClaimToken = claim.Token;
            delivery.ClaimExpiresUtc = claim.ExpiresUtc;
            delivery.NextAttemptUtc = null;
            delivery.ReasonCode = null;
            db.Attempts.Add(new DeliveryAttempt
            {
                DeliveryId = id, Ordinal = ordinal, StartedUtc = now, Outcome = "Started"
            });
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        if (delivery.State == DeliveryState.Uncertain) NotificationMetrics.Count("uncertain");
        return new(delivery.State, claim, claim == null ? delivery.ClaimExpiresUtc ?? delivery.NextAttemptUtc : null);
    }

    private static void Complete(NotificationDelivery delivery, DeliveryAttempt attempt,
        SendResult result, DateTime now, bool superseded, bool expired = false)
    {
        delivery.ClaimToken = null;
        delivery.ClaimExpiresUtc = null;
        attempt.FinishedUtc = now;
        var outcome = Enum.IsDefined(result.Outcome) ? result.Outcome : SendOutcome.Uncertain;
        attempt.Outcome = outcome.ToString();
        switch (outcome)
        {
            case SendOutcome.Simulated:
                delivery.State = DeliveryState.Simulated;
                if (result.Receipt is { Length: > 0 and <= 128 } receipt &&
                    receipt.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':'))
                    delivery.ProviderReceipt = receipt;
                break;
            case SendOutcome.Transient:
                attempt.ReasonCode = "transient";
                if (attempt.Ordinal >= MaxAttempts)
                {
                    delivery.State = DeliveryState.Rejected;
                    delivery.ReasonCode = "exhausted";
                }
                else if (superseded)
                    delivery.Suppress("superseded");
                else
                {
                    delivery.State = DeliveryState.Pending;
                    delivery.ReasonCode = "transient";
                    delivery.NextAttemptUtc = now.AddSeconds(1 << (attempt.Ordinal - 1));
                }
                break;
            case SendOutcome.Permanent:
                delivery.State = DeliveryState.Rejected;
                delivery.ReasonCode = attempt.ReasonCode = "permanent";
                break;
            default:
                delivery.State = DeliveryState.Uncertain;
                delivery.ReasonCode = attempt.ReasonCode = expired ? "claim_expired" : "uncertain";
                break;
        }
    }
}
