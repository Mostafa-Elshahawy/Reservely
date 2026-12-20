using System.Text.Json.Nodes;
using System.Text.Json;
using Reservely.Contracts;
using Reservely.Search.Api.Domain;
using Reservely.Search.Api.Infrastructure;
using Reservely.Search.IntegrationTests.Infrastructure;
using Xunit;

namespace Reservely.Search.IntegrationTests;

public class QueryMappingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 1, 0, 0, TimeSpan.Zero);
    private static readonly FlightQuery Query = new("from", "to", new(2026,12,15), 2,
        null, null, 10000, "priceDesc", 1, 20);
    private static readonly ProjectionHead Head = new("reservely-flights-a", Now);
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static ElasticsearchFlightIndex Index(RecordingHandler handler) =>
        new(new(new HttpClient(handler) { BaseAddress = new("https://elastic.test/") }));

    [Fact]
    public async Task Cheap_and_available_must_be_true_of_the_same_cabin_even_for_sort()
    {
        var handler = new RecordingHandler(
            """{"_index":"reservely-flights-a","found":true,"_source":{"kind":"control","projectionAsOfUtc":"2026-12-15T01:00:00Z"}}""",
            """{"timed_out":false,"_shards":{"failed":0},"hits":{"hits":[]}}""");
        var index = Index(handler);
        var head = await index.ResolveAsync(Token);
        Assert.Equal(Head, head);
        var page = await index.SearchAsync(head, Query, Now, Token);
        Assert.Empty(page.Items);
        Assert.Equal("/reservely-flights/_doc/_projection", handler.Requests[0].Path);
        Assert.StartsWith("/reservely-flights-a/_search", handler.Requests[1].Path);
        var body = handler.Requests[1].Body!;
        var filters = body["query"]!["bool"]!["filter"]!.AsArray();
        Assert.Contains(filters, f => (string?)f!["term"]?["status"] == "Scheduled");
        Assert.Contains(filters, f => (bool?)f!["term"]?["isDeleted"] == false);
        Assert.Contains(filters, f => (string?)f!["term"]?["kind"] == "flight");
        Assert.Contains(filters, f => (long?)f!["range"]?["departureUtcTicks"]?["gt"] == Now.AddHours(4).UtcTicks);
        var nested = filters.Single(f => f!["nested"] != null)!["nested"]!;
        Assert.Equal("cabins", (string?)nested["path"]);
        Assert.NotNull(nested["inner_hits"]);
        var parts = nested["query"]!["bool"]!["filter"]!.AsArray();
        int seats = (int)parts.Single(f => f!["range"]?["cabins.availableSeats"] != null)!["range"]!["cabins.availableSeats"]!["gte"]!;
        long max = (long)parts.Single(f => f!["range"]?["cabins.priceMinor"] != null)!["range"]!["cabins.priceMinor"]!["lte"]!;
        var cabins = new[] { (Seats: 0, Price: 5000), (Seats: 3, Price: 15000) };
        Assert.DoesNotContain(cabins, c => c.Seats >= seats && c.Price <= max);
        var sort = body["sort"]!;
        var fare = sort[0]!["cabins.priceMinor"]!;
        Assert.True(JsonNode.DeepEquals(nested["query"], fare["nested"]!["filter"]));
        Assert.Equal("min", (string?)fare["mode"]);
        Assert.Equal("desc", (string?)fare["order"]);
        Assert.Equal("asc", (string?)sort[1]!["departureUtcTicks"]);
        Assert.Equal("asc", (string?)sort[2]!["id"]);
    }

    [Fact]
    public async Task One_tick_after_cutoff_is_eligible_and_indexed_exactly()
    {
        var now = Now.AddTicks(3);
        var expected = now.AddHours(4).AddTicks(1);
        var document = new FlightSearchDocument(1, 0, false, "hash", Now) { DepartureUtc = expected };
        var indexed = JsonSerializer.SerializeToElement(document, ElasticsearchClient.Json);
        Assert.Equal(expected.UtcTicks, indexed.GetProperty("departureUtcTicks").GetInt64());
        var handler = new RecordingHandler(Reply("2026-12-15T05:00:00.0000004Z", 1, 2, 10000));
        var page = await Index(handler).SearchAsync(Head, Query, now, Token);
        Assert.Equal(expected, Assert.Single(page.Items).DepartureUtc);
        var filters = handler.Requests.Single().Body!["query"]!["bool"]!["filter"]!.AsArray();
        Assert.Contains(filters, f => (long?)f!["range"]?["departureUtcTicks"]?["gt"] == expected.UtcTicks - 1);
    }

    private static string Reply(string departure, int cabin, int seats, long fare) => $$$$$"""
        {"timed_out":false,"_shards":{"failed":0},"hits":{"hits":[
          {"_source":{"id":1,"revision":0,"airline":"A","flightNumber":"A1","departureAirport":"X",
          "arrivalAirport":"Y","departureUtc":"{{{{{departure}}}}}","arrivalUtc":"2026-12-16T08:00:00Z"},
          "inner_hits":{"cabins":{"hits":{"hits":[{"_source":{
            "classType":{{{{{cabin}}}}},"availableSeats":{{{{{seats}}}}},"priceMinor":{{{{{fare}}}}} }}]}}}}
        ]}}
        """;

    [Theory]
    [InlineData("2026-12-15T05:00:00Z", 1, 2, 10000)]
    [InlineData("2026-12-16T00:00:00Z", 1, 2, 10000)]
    [InlineData("2026-12-15T06:00:00Z", 0, 2, 10000)]
    [InlineData("2026-12-15T06:00:00Z", 1, 1, 10000)]
    [InlineData("2026-12-15T06:00:00Z", 1, 2, 999)]
    [InlineData("2026-12-15T06:00:00Z", 1, 2, 10001)]
    public async Task Ineligible_hits_fail_closed(string departure, int cabin, int seats, long fare)
    {
        var index = Index(new(Reply(departure, cabin, seats, fare)));
        var query = Query with { Cabin = 1, MinPriceMinor = 1000 };
        await Assert.ThrowsAsync<InvalidDataException>(() => index.SearchAsync(Head, query, Now, Token));
    }

    [Fact]
    public async Task Final_window_preserves_exact_price_and_revision_zero()
    {
        var handler = new RecordingHandler("""
            {"timed_out":false,"_shards":{"failed":0},"hits":{"hits":[
              {"_source":{"id":1,"revision":0,"airline":"A","flightNumber":"A1","departureAirport":"X",
              "arrivalAirport":"Y","departureUtc":"2026-12-15T05:00:01Z","arrivalUtc":"2026-12-15T08:00:00Z"},
              "inner_hits":{"cabins":{"hits":{"hits":[{"_source":{"classType":1,"availableSeats":3,"priceMinor":999999999999999999}}]}}}}
            ]}}
            """);
        var page = await Index(handler).SearchAsync(Head, Query with { MaxPriceMinor = null, Page = 1000, PageSize = 1 }, Now, Token);
        Assert.Equal(1, (int)handler.Requests.Single().Body!["size"]!);
        Assert.False(page.HasNext);
        var flight = Assert.Single(page.Items);
        Assert.Equal(0, flight.Revision);
        Assert.Equal("9999999999999999.99", Assert.Single(flight.Cabins).UnitPrice);
    }

    [Theory]
    [InlineData(32, true)]
    [InlineData(33, false)]
    public async Task Next_page_requires_a_complete_window_within_the_cap(int number, bool hasNext)
    {
        var response = JsonNode.Parse(Reply("2026-12-15T06:00:00Z", 1, 2, 10000))!;
        var hits = response["hits"]!["hits"]!.AsArray();
        for (var id = 2; id <= 31; id++)
        {
            var hit = hits[0]!.DeepClone();
            hit["_source"]!["id"] = id;
            hits.Add(hit);
        }
        var index = Index(new(response.ToJsonString()));
        var page = await index.SearchAsync(Head, Query with { Page = number, PageSize = 30 }, Now, Token);
        Assert.Equal(hasNext, page.HasNext);
    }

    [Fact]
    public async Task Two_airports_share_one_localized_bucket_with_prefix_reapplied()
    {
        var handler = new RecordingHandler("""
            {"timed_out":false,"_shards":{"failed":0},"aggregations":{"places":{"matching":{"cities":{"buckets":[
              {"doc_count":2,"label":{"hits":{"hits":[{"_source":{"id":"c","city":"Cairo","country":"Egypt",
                "arabicCity":"القاهرة","arabicCountry":"مصر"}}]}}}
            ]}}}}}
            """);
        var cities = await Index(handler).SuggestAsync(new("CA", "ar"), Token);
        Assert.Equal("القاهرة، مصر", Assert.Single(cities).Label);
        var body = handler.Requests.Single().Body!;
        var matching = body["aggs"]!["places"]!["aggs"]!["matching"]!;
        Assert.Equal("CA", (string?)matching["filter"]!["term"]!["places.prefixes"]);
        var terms = matching["aggs"]!["cities"]!["terms"]!;
        Assert.Equal("places.sortAr", (string?)terms["field"]);
        Assert.Equal(8, (int)terms["size"]!);
        Assert.Equal("asc", (string?)terms["order"]!["_key"]);
    }

    [Theory]
    [InlineData("""{"timed_out":true,"_shards":{"failed":0},"hits":{"hits":[]}}""")]
    [InlineData("""{"timed_out":false,"_shards":{"failed":1},"hits":{"hits":[]}}""")]
    [InlineData("{}")]
    public async Task Unusable_results_fail_closed(string reply)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Index(new(reply)).SearchAsync(Head, Query, Now, Token));
    }

    [Fact]
    public void First_tombstone_roundtrips_without_route_or_flight_details()
    {
        var tombstone = FlightSearchDocument.From(new FlightTombstoneV1(1, 0), "hash", null, Now);
        var source = JsonSerializer.SerializeToElement(tombstone, ElasticsearchClient.Json);
        Assert.False(source.TryGetProperty("cabins", out _));
        Assert.Equal(tombstone, source.Deserialize<FlightSearchDocument>(ElasticsearchClient.Json));
    }

    [Fact]
    public void Projection_indexes_both_aliases_and_rejects_fractional_minor_units()
    {
        var city = IndexedPlace.From(Place.From("Egypt", "Cairo"));
        Assert.Contains("CA", city.Prefixes);
        Assert.Contains("الق", city.Prefixes);
        Assert.EndsWith(city.Id, city.SortAr);
        Assert.Equal(1001, IndexedCabin.From(new(0, 2, 1, 10.01m)).PriceMinor);
        Assert.Throws<InvalidDataException>(() => IndexedCabin.From(new(0, 2, 1, 10.011m)));
    }

    [Fact]
    public void Mapping_keeps_nested_boundaries_and_integer_fares()
    {
        var schema = ElasticsearchFlightIndex.Mapping(2);
        Assert.Equal(2, (int)schema["settings"]!["number_of_replicas"]!);
        Assert.Equal("strict", (string?)schema["mappings"]!["dynamic"]);
        var fields = schema["mappings"]!["properties"]!;
        Assert.Equal("long", (string?)fields["departureUtcTicks"]!["type"]);
        Assert.Equal("nested", (string?)fields["places"]!["type"]);
        Assert.Equal("nested", (string?)fields["cabins"]!["type"]);
        Assert.Equal("long", (string?)fields["cabins"]!["properties"]!["priceMinor"]!["type"]);
    }
}
