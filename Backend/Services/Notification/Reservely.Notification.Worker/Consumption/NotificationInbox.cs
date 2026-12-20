using System.Text.Json;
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
        ct.ThrowIfCancellationRequested();
        var notice = ReservationNotice.Parse(consumer, message);
        try
        {
            var registration = await store.RegisterAsync(notice, hash, activationUtc, ct);
            switch (registration.Disposition)
            {
                case Disposition.Conflict:
                    return InboxResult.Conflict;
                case Disposition.Simulated:
                    return InboxResult.Duplicate;
                case Disposition.Suppressed:
                    return InboxResult.Applied;
                case Disposition.Eligible:
                    var result = await processor.ProcessAsync(registration.DeliveryId, ct);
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
