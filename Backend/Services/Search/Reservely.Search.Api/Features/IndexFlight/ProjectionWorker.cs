using Reservely.Messaging.RabbitMq;
using Reservely.Search.Api.Features.RebuildIndex;
using Reservely.Search.Api.Domain;
using Reservely.Search.Api.Infrastructure;

namespace Reservely.Search.Api.Features.IndexFlight;

public interface IProjectionSubscription
{
    Task RunAsync(string[] indices, Action ready, CancellationToken ct);
}

public sealed class ProjectionSubscription(ProjectionTargets targets, RabbitConsumer consumer,
    ProjectionStore store, FlightInbox inbox, TimeProvider clock, ILogger<ProjectionSubscription> log,
    SearchOptions options) : IProjectionSubscription
{
    private int running;

    public async Task RunAsync(string[] indices, Action ready, CancellationToken ct)
    {
        if (indices.Length is < 1 or > 2 || indices.Distinct().Count() != indices.Length)
            throw new ArgumentException("Expected one or two distinct targets.", nameof(indices));
        if (Interlocked.Exchange(ref running, 1) != 0)
            throw new InvalidOperationException("Projection already active.");
        targets.Indices = [.. indices];
        int seconds = 1;
        try
        {
            if (options.Role == SearchRole.Rebuild)
            {
                int failures = 0;
                try
                {
                    await consumer.SubscribeAsync(FlightInbox.Queue, ct, ready,
                        failed: () => Interlocked.Increment(ref failures), drainOnCancel: true);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                if (!ct.IsCancellationRequested || Volatile.Read(ref failures) != 0)
                    throw new IOException("Rebuild delivery failed.");
                return;
            }
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    // A missing control is valid for an empty rebuild candidate. A missing index is not.
                    foreach (var index in targets.Indices)
                        await store.ReadAsync<ProjectionControl>(index, ElasticsearchClient.ControlId, ct);
                    await inbox.RecoverAsync(ct);
                    await consumer.SubscribeAsync(FlightInbox.Queue, ct, ready, () => seconds = 1);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    log.LogWarning("Search subscription paused after {ErrorKind}", ex.GetType().Name);
                }
                await Task.Delay(TimeSpan.FromSeconds(seconds), clock, ct);
                seconds = Math.Min(seconds * 2, 30);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            targets.Indices = [];
            Volatile.Write(ref running, 0);
        }
    }
}

public sealed class ProjectionWorker(IFlightIndex index, IProjectionSubscription subscription,
    ProjectionOwnership ownership, ILogger<ProjectionWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int seconds = 1;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Bootstrap must be able to acquire ownership while no alias exists.
                await index.ResolveAsync(stoppingToken);
                await using var owner = await ownership.AcquireAsync(stoppingToken);
                var head = await index.ResolveAsync(stoppingToken);
                await subscription.RunAsync([head.Index], () => log.LogInformation("Inventory subscriber ready"), stoppingToken);
                return;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Waiting for initialized flight alias after {ErrorKind}", ex.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(seconds), stoppingToken);
                seconds = Math.Min(seconds * 2, 30);
                continue;
            }
        }
    }
}
