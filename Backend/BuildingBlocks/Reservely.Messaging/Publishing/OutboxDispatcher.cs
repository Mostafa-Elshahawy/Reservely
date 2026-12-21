using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Reservely.Messaging;

public sealed class OutboxDispatcher(IOutboxStore store, IEventTransport transport, ILogger<OutboxDispatcher> log)
{
    public async Task DispatchAsync(CancellationToken ct)
    {
        foreach (var id in await store.DueAsync(50, ct))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var claim = await store.TryClaimAsync(id, ct);
                if (claim == null) continue;
                var outcome = await PublishAsync(claim, ct);
                if (!await store.FinishAsync(claim, outcome, ct))
                    MessagingMetrics.Stale.Add(1);
                else if (outcome != PublishOutcome.Confirmed)
                    log.LogWarning("Publish {Id} attempt {Attempt} ended with {Outcome}", id, claim.Attempts, outcome);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError("Outbox item {Id} failed with {Kind}", id, ex.GetType().Name);
            }
        }
    }

    private async Task<PublishOutcome> PublishAsync(Claim claim, CancellationToken ct)
    {
        using var span = MessageTracing.StartPublish(claim);
        var result = PublishOutcome.Unknown;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var start = Stopwatch.GetTimestamp();
        MessagingMetrics.Attempts.Add(1);
        try
        {
            result = await transport.PublishAsync(claim, timeout.Token);
            if (result == PublishOutcome.Returned) MessagingMetrics.Returns.Add(1);
            return result;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return PublishOutcome.Unknown; }
        finally
        {
            MessagingMetrics.Latency.Record(Stopwatch.GetElapsedTime(start).TotalSeconds);
            span?.SetTag("reservely.publish.outcome", result.ToString());
            if (result != PublishOutcome.Confirmed && !ct.IsCancellationRequested)
                span?.SetStatus(ActivityStatusCode.Error);
        }
    }
}
