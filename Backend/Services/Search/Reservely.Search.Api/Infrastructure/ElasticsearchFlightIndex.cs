using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Reservely.Search.Api.Domain;
using Reservely.Search.Api.Features.SearchFlights;

namespace Reservely.Search.Api.Infrastructure;

public interface IFlightIndex
{
    Task<ProjectionHead> ResolveAsync(CancellationToken ct);
    Task<FlightPage> SearchAsync(ProjectionHead head, FlightQuery query, DateTimeOffset now, CancellationToken ct);
    Task<CityHit[]> SuggestAsync(CityQuery query, CancellationToken ct);
}

public sealed class ElasticsearchFlightIndex(ElasticsearchClient client) : IFlightIndex
{
    private const string Alias = ElasticsearchClient.Alias;
    private const string SearchPath = "_search?allow_partial_search_results=false";

    public static JsonNode Mapping(int replicas)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(replicas);
        using var stream = typeof(ElasticsearchFlightIndex).Assembly
            .GetManifestResourceStream(typeof(ElasticsearchFlightIndex), "FlightMapping.json")!;
        var schema = JsonNode.Parse(stream)!;
        schema["settings"]!["number_of_replicas"] = replicas;
        return schema;
    }

    public Task<ProjectionHead> ResolveAsync(CancellationToken ct) =>
        ReadAsync($"{Alias}/_doc/{ElasticsearchClient.ControlId}", null, root =>
        {
            var source = root.GetProperty("_source");
            var index = root.GetProperty("_index").GetString();
            var time = source.GetProperty("projectionAsOfUtc").GetDateTimeOffset();
            if (!root.GetProperty("found").GetBoolean() || source.GetProperty("kind").GetString() != "control"
                || time == default || index is null || !index.StartsWith(Alias + "-", StringComparison.Ordinal)
                || index.Length == Alias.Length + 1 || index.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
                throw new InvalidDataException("Invalid projection metadata.");
            return new ProjectionHead(index, time.ToUniversalTime());
        }, ct);

    public Task<FlightPage> SearchAsync(ProjectionHead head, FlightQuery query, DateTimeOffset now, CancellationToken ct) =>
        ReadAsync($"{head.Index}/{SearchPath}", FlightQueryBuilder.Build(query, now), root =>
        {
            var hits = Hits(root).Select(hit => Flight(hit, query, now)).ToArray();
            if (hits.Length > query.PageSize + 1 || hits.Select(h => h.FlightId).Distinct().Count() != hits.Length)
                throw new InvalidDataException("Invalid flight page.");
            return new FlightPage(hits.Take(query.PageSize).ToArray(), query.Page, query.PageSize,
                hits.Length > query.PageSize && (query.Page + 1) * query.PageSize <= 1000, head.ProjectionAsOfUtc, false);
        }, ct);

    public Task<CityHit[]> SuggestAsync(CityQuery query, CancellationToken ct) =>
        ReadAsync($"{Alias}/{SearchPath}", CityQueryBuilder.Build(query), root =>
        {
            var buckets = root.GetProperty("aggregations").GetProperty("places").GetProperty("matching")
                .GetProperty("cities").GetProperty("buckets");
            var cities = buckets.EnumerateArray().Select(bucket =>
                Source<Place>(Hits(bucket.GetProperty("label")).Single()).Localize(query.Lang)).ToArray();
            if (cities.Length > 8 || cities.Select(c => c.Id).Distinct().Count() != cities.Length)
                throw new InvalidDataException("Invalid city buckets.");
            return cities;
        }, ct);

    private static JsonElement.ArrayEnumerator Hits(JsonElement root) =>
        root.GetProperty("hits").GetProperty("hits").EnumerateArray();

    private static T Source<T>(JsonElement hit) where T : class =>
        hit.GetProperty("_source").Deserialize<T>(ElasticsearchClient.Json) ?? throw new InvalidDataException();

    private sealed record Row(long Id, long Revision, string Airline, string FlightNumber,
        string DepartureAirport, string ArrivalAirport, DateTimeOffset DepartureUtc, DateTimeOffset ArrivalUtc);

    private static FlightHit Flight(JsonElement hit, FlightQuery query, DateTimeOffset now)
    {
        var row = Source<Row>(hit);
        var cabins = Hits(hit.GetProperty("inner_hits").GetProperty("cabins")).Select(Source<IndexedCabin>).ToArray();
        if (row.Id <= 0 || row.Revision < 0 || row.ArrivalUtc <= row.DepartureUtc || cabins.Length is < 1 or > 3 ||
            DateOnly.FromDateTime(row.DepartureUtc.UtcDateTime) != query.Date ||
            row.DepartureUtc - now <= TimeSpan.FromHours(4) ||
            cabins.Any(c => c.ClassType is < 0 or > 2 || c.PriceMinor < 0 || c.AvailableSeats < query.Passengers ||
                (query.Cabin.HasValue && c.ClassType != query.Cabin) ||
                c.PriceMinor < query.MinPriceMinor || c.PriceMinor > query.MaxPriceMinor) ||
            cabins.DistinctBy(c => c.ClassType).Count() != cabins.Length)
            throw new InvalidDataException("Invalid flight hit.");
        return new(row.Id, row.Revision, row.Airline, row.FlightNumber, row.DepartureAirport, row.ArrivalAirport,
            row.DepartureUtc.ToUniversalTime(), row.ArrivalUtc.ToUniversalTime(),
            cabins.Select(c => new CabinHit(c.ClassType, c.AvailableSeats,
                (c.PriceMinor / 100m).ToString("F2", CultureInfo.InvariantCulture))).ToArray());
    }

    private async Task<T> ReadAsync<T>(string path, object? query, Func<JsonElement, T> parse, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var response = await client.SendAsync(query is null ? HttpMethod.Get : HttpMethod.Post, path, query, budget.Token);
            var root = response.RequireSuccess();
            if (query is not null && (root.GetProperty("timed_out").GetBoolean()
                || root.GetProperty("_shards").GetProperty("failed").GetInt32() != 0))
                throw new InvalidDataException("Incomplete search results.");
            return parse(root);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Search read exceeded its budget.");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("Malformed Elasticsearch response.");
        }
    }
}
