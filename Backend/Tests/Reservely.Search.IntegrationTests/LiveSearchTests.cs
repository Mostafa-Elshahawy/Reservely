using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Reservely.Contracts;
using Reservely.Search.Api.Domain;
using Reservely.Search.IntegrationTests.Infrastructure;
using Xunit;

namespace Reservely.Search.IntegrationTests;

public class LiveSearchTests
{
    private static readonly DateTime Date = DateTime.UtcNow.Date.AddDays(4);
    private static readonly string From = Place.From("Egypt", "Cairo").Id;
    private static readonly string To = Place.From("UK", "London").Id;
    private static string Url(int day = 0) =>
        $"/api/search/flights?from={From}&to={To}&date={Date.AddDays(day):yyyy-MM-dd}&passengers=2";

    private static FlightDocumentV1 Flight(long revision = 0, int day = 0) =>
        new(1, revision, "Air", "A1", "Scheduled", "02:00", 1, 2, Date.AddDays(day), Date.AddDays(day).AddHours(2),
            "CAI", "LHR", "Cairo", "Egypt", "London", "UK", Date.AddDays(-5), null,
            [new(0, 10, 1, 50), new(1, 10, 3, 100.25m)]);

    [SearchFact]
    public async Task CityAndCabinIsolation()
    {
        await using var cluster = new SearchClusterFixture();
        await cluster.BuildAsync(Flight(), Flight() with { Id = 2, DepartureAirport = "SPX" },
            Flight() with { Id = 3, DepartureCountry = "USA" });
        var en = await cluster.Api.GetFromJsonAsync<JsonElement>("/api/search/cities?q=ca", cluster.Token);
        Assert.Equal(2, en.GetProperty("items").GetArrayLength());
        var ar = await cluster.Api.GetFromJsonAsync<JsonElement>("/api/search/cities?q=الق&lang=ar", cluster.Token);
        var cairo = Assert.Single(ar.GetProperty("items").EnumerateArray());
        Assert.Equal(From, cairo.GetProperty("id").GetString());
        Assert.Equal("القاهرة", cairo.GetProperty("city").GetString());
        Assert.Empty((await cluster.PageAsync(Url() + "&maxPrice=60")).Items);
        var first = await cluster.PageAsync(Url() + "&pageSize=1");
        Assert.True(first.HasNext);
        Assert.Equal("100.25", Assert.Single(Assert.Single(first.Items).Cabins).UnitPrice);
        var second = await cluster.PageAsync(Url() + "&pageSize=1&page=2");
        Assert.False(second.HasNext);
        Assert.Equal("SPX", Assert.Single(second.Items).DepartureAirport);
    }

    [SearchFact]
    public async Task DuplicateAndLateDeletion()
    {
        await using var cluster = new SearchClusterFixture();
        await cluster.BuildAsync(Flight());
        await cluster.StartProjectorAsync();
        var deletion = new FlightTombstoneV1(1, 3);
        await cluster.PublishAsync(deletion, deletion, Flight(2), Flight(1) with { Id = 2 });
        // A later delivery on the same serial consumer fences the preceding replays.
        await cluster.UntilAsync(async () => (await cluster.PageAsync(Url())).Items is [{ FlightId: 2 }]);
        Assert.Equal(0u, await cluster.Probe.DeadLettersAsync(cluster.Token));
        Assert.Equal(3, await cluster.RevisionAsync(1));
    }

    [SearchFact]
    public async Task RebuildWithConcurrentChanges()
    {
        await using var cluster = new SearchClusterFixture();
        await cluster.BuildAsync(Flight());
        var old = await cluster.IndexAsync();
        await cluster.BuildDuringAsync(async () =>
        {
            await cluster.PublishAsync(Flight(2), new FlightTombstoneV1(2, 3));
            await cluster.UntilAsync(async () => await cluster.RevisionAsync(2) == 3);
            Assert.Equal(old, await cluster.IndexAsync());
            Assert.Equal(2, Assert.Single((await cluster.PageAsync(Url())).Items).Revision);
            // Finish the export with a burst still in flight. All prefetched deliveries must drain.
            await cluster.PublishAsync(Flight(3), Flight(4), Flight(5));
        }, Flight(1), Flight(1) with { Id = 2 });
        Assert.NotEqual(old, await cluster.IndexAsync());
        Assert.Equal(5, Assert.Single((await cluster.PageAsync(Url())).Items).Revision);
        Assert.Equal(3, await cluster.RevisionAsync(2));
        Assert.Equal((0u, 0u), await cluster.Probe.InspectAsync(cluster.Token));
    }

    [SearchFact]
    public async Task InterruptedRebuildKeepsAlias()
    {
        await using var cluster = new SearchClusterFixture();
        await cluster.BuildAsync(Flight());
        var old = await cluster.IndexAsync();
        await cluster.InterruptAsync();
        Assert.Equal(old, await cluster.IndexAsync());
        Assert.Single((await cluster.PageAsync(Url())).Items);
        await cluster.StartProjectorAsync();
        await cluster.PublishAsync(Flight(1));
        await cluster.UntilAsync(async () => await cluster.RevisionAsync(1) == 1);
    }

    [SearchFact]
    public async Task RouteMoveInvalidatesBothDates()
    {
        await using var cluster = new SearchClusterFixture();
        await cluster.BuildAsync(Flight());
        await cluster.StartProjectorAsync();
        await cluster.WarmAsync(Url());
        Assert.Empty((await cluster.PageAsync(Url(1))).Items);
        var before = await cluster.RouteVersionsAsync(From, To, Date);
        await cluster.PublishAsync(Flight(1, 1));
        await cluster.UntilAsync(async () =>
        {
            var after = await cluster.RouteVersionsAsync(From, To, Date);
            return before.Today != after.Today && before.Next != after.Next;
        });
        Assert.Empty((await cluster.PageAsync(Url())).Items);
        Assert.Equal(1, Assert.Single((await cluster.PageAsync(Url(1))).Items).Revision);
    }

    [SearchFact]
    public async Task CacheOutageAndRecovery()
    {
        await using var cluster = new SearchClusterFixture();
        await cluster.BuildAsync(Flight());
        await cluster.StartProjectorAsync();
        using var listener = new MeterListener();
        int hits = 0;
        listener.InstrumentPublished = (metric, l) =>
        {
            if (metric.Meter.Name == "Reservely.Search" && metric.Name == "cache.hits") l.EnableMeasurementEvents(metric);
        };
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => Interlocked.Increment(ref hits));
        listener.Start();
        await cluster.WarmAsync(Url());
        Assert.False((await cluster.PageAsync(Url())).CacheDegraded);
        Assert.True(hits > 0);
        var key = "search:v1:" + await cluster.IndexAsync();
        var version = await cluster.Redis.StringGetAsync(key);
        Assert.True(version.HasValue);
        try
        {
            await cluster.SetCacheAccessAsync(false);
            Assert.True((await cluster.PageAsync(Url())).CacheDegraded);
            await cluster.PublishAsync(Flight(1), new FlightTombstoneV1(2, 1));
            await cluster.UntilAsync(async () => await cluster.RevisionAsync(2) == 1);
            await cluster.UntilAsync(async () => (await cluster.PageAsync(Url())).Items is [{ Revision: 1 }]);
        }
        finally { await cluster.SetCacheAccessAsync(true); }
        await cluster.UntilAsync(async () => await cluster.Redis.StringGetAsync(key) != version);
        var recovered = await cluster.PageAsync(Url());
        Assert.False(recovered.CacheDegraded);
        Assert.Equal(1, Assert.Single(recovered.Items).Revision);
    }

    [SearchFact]
    public async Task IndexOutageLeavesMessagesPending()
    {
        await using var cluster = new SearchClusterFixture();
        await cluster.BuildAsync(Flight());
        await cluster.StartProjectorAsync();
        await cluster.WarmAsync(Url());
        var index = await cluster.IndexAsync();
        try
        {
            await cluster.SetReadBlockAsync(index, true);
            using var response = await cluster.Api.GetAsync(Url(), cluster.Token);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            await cluster.PublishAsync(Flight(1));
            await cluster.UntilAsync(async () => await cluster.Probe.InspectAsync(cluster.Token) == (1u, 0u));
            Assert.Equal(0u, await cluster.Probe.DeadLettersAsync(cluster.Token));
        }
        finally { await cluster.SetReadBlockAsync(index, false); }
        await cluster.UntilAsync(async () => (await cluster.PageAsync(Url())).Items is [{ Revision: 1 }]);
        await cluster.UntilAsync(async () => await cluster.Probe.InspectAsync(cluster.Token) == (0u, 1u));
        // A successful local retry alone does not prove RabbitMQ redelivery was acknowledged.
        await cluster.PublishAsync(new FlightTombstoneV1(2, 1));
        await cluster.UntilAsync(async () => await cluster.RevisionAsync(2) == 1);
        await cluster.StopProjectorAsync();
        Assert.Equal((0u, 0u), await cluster.Probe.InspectAsync(cluster.Token));
        Assert.Equal(0u, await cluster.Probe.DeadLettersAsync(cluster.Token));
    }
}
