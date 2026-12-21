using System.Text.Json;
using System.Diagnostics;
using Reservely.Contracts;
using Reservely.Messaging;
using Reservely.Notification.Worker.Delivery;
using Reservely.Notification.Worker.Domain;
using Reservely.Notification.Worker.Persistence;
using SendDecision = Reservely.Notification.Worker.Delivery.DeliveryDecision;

namespace Reservely.Notification.Worker.Consumption;

public sealed class NotificationInbox(DeliveryStore store, DeliveryProcessor processor, DateTime activationUtc)
    : IInboxTransaction
{
    public async Task<InboxResult> ApplyOnceAsync(string consumer, EventEnvelope<JsonElement> message,
        ReadOnlyMemory<byte> hash, CancellationToken ct)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            var result = await ProcessAsync(consumer, message, hash, ct);
            if (result != InboxResult.Conflict) NotificationMetrics.Count("ack_decision");
            return result;
        }
        finally
        {
            NotificationMetrics.Duration.Record(Stopwatch.GetElapsedTime(start).TotalSeconds);
        }
    }

    private async Task<InboxResult> ProcessAsync(string consumer, EventEnvelope<JsonElement> message,
        ReadOnlyMemory<byte> hash, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var notice = ReservationNotice.Parse(consumer, message);
        try
        {
            var registration = await store.RegisterAsync(notice, hash, activationUtc, ct);
            const string outcome = "reservely.notification.outcome";
            if (registration.Disposition != Disposition.Eligible)
                Activity.Current?.SetTag(outcome, registration.Disposition == Disposition.Simulated
                    ? "Duplicate" : registration.Disposition.ToString());
            switch (registration.Disposition)
            {
                case Disposition.Conflict:
                    return InboxResult.Conflict;
                case Disposition.Simulated:
                    NotificationMetrics.Count("duplicate");
                    return InboxResult.Duplicate;
                case Disposition.Suppressed:
                    NotificationMetrics.Count("suppressed");
                    return InboxResult.Applied;
                case Disposition.Eligible:
                    var result = await processor.ProcessAsync(registration.DeliveryId, ct);
                    Activity.Current?.SetTag(outcome, result.ToString());
                    if (result is SendDecision.Simulated or SendDecision.Suppressed)
                        return InboxResult.Applied;
                    break;
                case Disposition.Rejected:
                case Disposition.Uncertain:
                    break;
                default:
                    throw new InvalidOperationException("Unexpected registration disposition.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            // Only the delivery processor may retry. Stop intake on any persistence failure.
            throw new InboxUnavailableException(error);
        }

        throw new InvalidDataException("Terminal notification outcome.");
    }
}
