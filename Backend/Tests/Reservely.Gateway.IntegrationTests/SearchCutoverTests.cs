using System.Net;
using System.Net.Http.Json;
using Reservely.Gateway.IntegrationTests.Infrastructure;

namespace Reservely.Gateway.IntegrationTests;

public sealed class SearchCutoverTests
{
    [Theory]
    [InlineData("/api/search/cities", "?q=%D9%82%D8%A7&lang=ar")]
    [InlineData("/api/search/flights", "?from=A%2BB&to=C%26D&date=2026-12-20&passengers=2")]
    public async Task AnonymousDiscoveryOnlyReachesSearch(string path, string query)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var backend = await StubUpstream.StartAsync(ct);
        await using var search = await StubUpstream.StartAsync(ct);
        await using var gateway = new ReservelyGatewayFactory(backend.BaseAddress, search: search.BaseAddress);
        using var client = gateway.CreateClient();
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User");
        client.DefaultRequestHeaders.Add("Cookie", "session=private");
        client.DefaultRequestHeaders.Add("X-Inventory-Key", "private");
        client.DefaultRequestHeaders.Add("X-Correlation-ID", "abc");
        client.DefaultRequestHeaders.Add("Origin", "http://localhost:3000");

        using var response = await client.GetAsync(path + query, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("http://localhost:3000", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Equal("abc", Assert.Single(response.Headers.GetValues("X-Correlation-ID")));
        Assert.Equal(new UpstreamRequest("GET", path, query, "abc", "", "", ""),
            await response.Content.ReadFromJsonAsync<UpstreamRequest>(ct));
        Assert.Equal(1, search.RequestCount);
        Assert.Equal(0, backend.RequestCount);
    }

    [Fact]
    public async Task SearchLocationDoesNotExposePrivateHost()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var backend = await StubUpstream.StartAsync(ct);
        await using var search = await StubUpstream.StartAsync(ct);
        search.GetLocationPath = "/api/search/cities?q=ca&lang=en";
        await using var gateway = new ReservelyGatewayFactory(backend.BaseAddress, search: search.BaseAddress);
        using var client = gateway.CreateClient();
        using var response = await client.GetAsync(search.GetLocationPath, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(search.GetLocationPath, response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task PrivateAndRetiredPathsAndWrongMethodsStayLocal()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var backend = await StubUpstream.StartAsync(ct);
        await using var gateway = new ReservelyGatewayFactory(backend.BaseAddress);
        using var client = gateway.CreateClient();
        foreach (var path in new[] { "/internal/flights/export", "/api/search/rebuild", "/api/search/broker",
                     "/api/flight/searchAvailability", "/api/search/health/ready" })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path, ct)).StatusCode);
        foreach (var path in new[] { "/api/search/cities", "/api/search/flights" })
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.PostAsync(path, null, ct)).StatusCode);
        Assert.Equal(0, backend.RequestCount);
    }

    [Fact]
    public async Task UnreachableSearchOnlyDisablesDiscovery()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var backend = await StubUpstream.StartAsync(ct);
        var search = await StubUpstream.StartAsync(ct);
        await search.DisposeAsync();
        await using var gateway = new ReservelyGatewayFactory(backend.BaseAddress, search: search.BaseAddress);
        using var client = gateway.CreateClient();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/search/cities", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/flight/all", ct)).StatusCode);
    }
}
