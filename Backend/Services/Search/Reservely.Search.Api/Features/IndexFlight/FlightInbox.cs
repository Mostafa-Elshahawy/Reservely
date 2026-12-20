using System.Diagnostics.Metrics;
using System.Text.Json;
using Reservely.Contracts;
using Reservely.Messaging;
using Reservely.Search.Api.Infrastructure;

namespace Reservely.Search.Api.Features.IndexFlight;

public sealed class ProjectionTargets(params string[] indices)
{
    public string[] Indices { get; internal set; } = indices;
}

public sealed class FlightInbox(ProjectionWriter writer, ProjectionTargets targets) : IInboxTransaction
{
    public const string Queue = "search.flights.v1";
    private static readonly Meter Meter = new("Reservely.Search.Projection");
    private static readonly Histogram<double> Lag = Meter.CreateHistogram<double>("projection.lag", "s");
    private static readonly Counter<long> Conflicts = Meter.CreateCounter<long>("projection.conflicts");

    public async Task<InboxResult> ApplyOnceAsync(string consumer, EventEnvelope<JsonElement> message,
        ReadOnlyMemory<byte> hash, CancellationToken ct)
    {
        if (consumer != Queue || message.ContractVersion != 1 || message.AggregateType != "flight" ||
            message.EventType is not (nameof(FlightPublishedV1) or nameof(FlightUpdatedV1) or
                nameof(InventoryChangedV1) or nameof(FlightStatusChangedV1)))
            throw new InvalidDataException("Unexpected Inventory contract.");

        FlightSnapshotV1 snapshot;
        try
        {
            snapshot = message.Data.GetProperty("isDeleted").GetBoolean()
                ? message.Data.Deserialize<FlightTombstoneV1>(ElasticsearchClient.Json)!
                : message.Data.Deserialize<FlightDocumentV1>(ElasticsearchClient.Json)!;
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid Inventory payload.", ex); }
        if (message.AggregateId != snapshot.Id || message.AggregateRevision != snapshot.Revision || snapshot.Revision <= 0)
            throw new InvalidDataException("Flight revision mismatch.");

        Lag.Record(Math.Max(0, (DateTime.UtcNow - message.OccurredAtUtc).TotalSeconds));
        try { return await ProjectAsync(snapshot, ct); }
        catch (InboxUnavailableException)
        {
            pending = snapshot;
            throw;
        }
    }

    // Serial dispatch stops on the first outage. Retry the failed write locally before
    // resubscribing so a read-only cluster cannot exhaust quorum redelivery limits.
    // RabbitMQ still owns the delivery and will redeliver it for acknowledgement.
    private FlightSnapshotV1? pending;

    public async Task RecoverAsync(CancellationToken ct)
    {
        if (pending is null) return;
        try { await ProjectAsync(pending, ct); }
        catch (InvalidDataException)
        {
            // Resume intake so the broker can redeliver and quarantine the rejected document.
        }
        pending = null;
    }

    private async Task<InboxResult> ProjectAsync(FlightSnapshotV1 snapshot, CancellationToken ct)
    {
        if (targets.Indices.Length == 0) throw new InboxUnavailableException();
        var outcome = InboxResult.Duplicate;
        foreach (var index in targets.Indices)
        {
            var result = await writer.ApplyAsync(index, snapshot, ct);
            if (result.Result == InboxResult.Conflict)
            {
                Conflicts.Add(1);
                return InboxResult.Conflict;
            }
            if (result.Result == InboxResult.Applied) outcome = InboxResult.Applied;
        }
        return outcome;
    }
}
