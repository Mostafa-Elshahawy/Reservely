using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Contracts;

namespace Reservely.Messaging;

public sealed class InboxUnavailableException(Exception? inner = null) : Exception("Inbox unavailable.", inner);

public sealed class InboxConsumer(IServiceScopeFactory scopes, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    public async Task<DeliveryDecision> HandleAsync(Delivery delivery, CancellationToken ct)
    {
        EventEnvelope<JsonElement> message;
        try
        {
            message = EventCodec.Decode(delivery.Payload);
            if (string.IsNullOrWhiteSpace(delivery.ConsumerName) || delivery.ConsumerName.Length > 150 ||
                EventRoutes.For(message.EventType, message.ContractVersion) != delivery.Route ||
                delivery.Headers.ContainsKey("traceParent") != (message.TraceParent != null) ||
                EventCodec.Headers(delivery.Payload).Any(pair =>
                    !delivery.Headers.TryGetValue(pair.Key, out var value) || value != pair.Value))
                return Reject();
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException) { return Reject(); }

        var hash = SHA256.HashData(delivery.Payload);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (ct.IsCancellationRequested) return DeliveryDecision.LeaveUnacked;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var inbox = scope.ServiceProvider.GetRequiredService<IInboxTransaction>();
                var result = await inbox.ApplyOnceAsync(delivery.ConsumerName, message, hash, ct);
                if (result == InboxResult.Conflict) return Reject();
                if (result == InboxResult.Duplicate) MessagingMetrics.Duplicates.Add(1);
                return DeliveryDecision.Ack;
            }
            catch (Exception) when (ct.IsCancellationRequested) { return DeliveryDecision.LeaveUnacked; }
            catch (InboxUnavailableException)
            {
                MessagingMetrics.Failures.Add(1);
                return DeliveryDecision.LeaveUnacked;
            }
            catch (InvalidDataException) { return Reject(); }
            catch (Exception)
            {
                if (attempt == 3) return Reject();
                MessagingMetrics.Failures.Add(1);
                var wait = TimeSpan.FromSeconds((1 << attempt) * (0.8 + Random.Shared.NextDouble() * 0.4));
                try { await (delay ?? Task.Delay)(wait, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return DeliveryDecision.LeaveUnacked; }
            }
        }
        return Reject();
    }

    private static DeliveryDecision Reject()
    {
        MessagingMetrics.Failures.Add(1);
        return DeliveryDecision.RejectToDeadLetter;
    }
}
