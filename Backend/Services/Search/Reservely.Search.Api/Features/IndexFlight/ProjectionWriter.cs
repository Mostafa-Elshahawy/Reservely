using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Reservely.Contracts;
using Reservely.Messaging;
using Reservely.Search.Api.Domain;
using Reservely.Search.Api.Features.RebuildIndex;
using Reservely.Search.Api.Infrastructure;

namespace Reservely.Search.Api.Features.IndexFlight;

public interface IProjectionInvalidator
{
    Task InvalidateAsync(string generation, RouteDate? previous, RouteDate? current, CancellationToken ct);
}

public sealed record ProjectionResult(InboxResult Result, FlightSearchDocument Document);

public sealed class ProjectionWriter(ProjectionStore store, IProjectionInvalidator invalidator, TimeProvider clock,
    RebuildManifest? manifest = null)
{
    public FlightSearchDocument Prepare(FlightSnapshotV1 snapshot)
    {
        if (snapshot.Id <= 0 || snapshot.Revision < 0 || snapshot.IsDeleted != (snapshot is FlightTombstoneV1))
            throw new InvalidDataException("Invalid flight identity.");
        if (snapshot is FlightDocumentV1 flight)
        {
            string[] fields = [flight.Airline, flight.FlightNumber, flight.Duration, flight.Status,
                flight.DepartureAirport, flight.ArrivalAirport, flight.DepartureCity, flight.DepartureCountry,
                flight.ArrivalCity, flight.ArrivalCountry];
            if (fields.Any(string.IsNullOrWhiteSpace) || flight.DepartureTime.Kind != DateTimeKind.Utc ||
                flight.ArrivalTime.Kind != DateTimeKind.Utc || flight.CreatedAt.Kind != DateTimeKind.Utc ||
                flight.UpdatedAt is { Kind: not DateTimeKind.Utc } || flight.ArrivalTime <= flight.DepartureTime ||
                flight.CreatedAt == default || flight.DepartureTime == default ||
                flight.FlightClasses.IsDefaultOrEmpty || flight.FlightClasses.Length > 3)
                throw new InvalidDataException("Invalid flight.");
            int last = -1;
            foreach (var cabin in flight.FlightClasses)
            {
                if (cabin == null || cabin.ClassType <= last || cabin.ClassType > 2 ||
                    cabin.AvailableSeats < 0 || cabin.AvailableSeats > cabin.TotalSeats ||
                    cabin.Price < 0 || cabin.Price > long.MaxValue / 100m || decimal.Round(cabin.Price, 2) != cabin.Price)
                    throw new InvalidDataException("Invalid cabin.");
                last = cabin.ClassType;
            }
            // Decimal serialization preserves scale. Make 50, 50.0 and 50.00 identical.
            snapshot = flight with { FlightClasses = [.. flight.FlightClasses.Select(c =>
                c with { Price = (long)(c.Price * 100m) / 100m })] };
        }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, snapshot.GetType(), ElasticsearchClient.Json);
        return FlightSearchDocument.From(snapshot, Convert.ToHexString(SHA256.HashData(bytes)), null, clock.GetUtcNow());
    }

    public async Task<ProjectionResult> ApplyAsync(string index, FlightSnapshotV1 snapshot, CancellationToken ct)
    {
        var next = Prepare(snapshot);
        manifest?.Record(index, next);
        var id = next.Id.ToString(CultureInfo.InvariantCulture);
        try
        {
            for (int attempt = 0; attempt <= 5; attempt++)
            {
                if (attempt > 0) SearchMetrics.Retries.Add(1);
                var previous = await store.ReadAsync<FlightSearchDocument>(index, id, ct);
                var old = previous?.Source;
                if (old?.Revision > next.Revision) return new(InboxResult.Duplicate, old);
                if (old?.Revision == next.Revision)
                {
                    if (old.SnapshotHash != next.SnapshotHash) return new(InboxResult.Conflict, old);
                    var visible = await store.ReadAsync<FlightSearchDocument>(index, id, ct, visible: true);
                    if (visible?.Sequence != previous!.Sequence || visible.Term != previous.Term)
                        throw new IOException("Projection is not yet searchable.");
                    return await CompleteAsync(index, old, InboxResult.Duplicate, ct);
                }
                var document = next with { PreviousRoute = old?.Route ?? old?.PreviousRoute };
                if (await store.PutAsync(index, id, document, previous, ct))
                    return await CompleteAsync(index, document, InboxResult.Applied, ct);
            }
            throw new IOException("Projection write contention.");
        }
        catch (DocumentRejectedException ex)
        {
            throw new InvalidDataException("Elasticsearch rejected the flight document.", ex);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            throw new InboxUnavailableException(ex);
        }
    }

    private async Task<ProjectionResult> CompleteAsync(string index, FlightSearchDocument document,
        InboxResult result, CancellationToken ct)
    {
        await store.AdvanceAsync(index, document.AppliedAtUtc, ct);
        await invalidator.InvalidateAsync(index, document.PreviousRoute, document.Route, ct);
        return new(result, document);
    }
}
