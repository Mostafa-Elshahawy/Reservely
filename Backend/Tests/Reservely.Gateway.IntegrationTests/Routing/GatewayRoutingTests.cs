using System.Net;
using System.Net.Http.Json;
using Reservely.Gateway.IntegrationTests.Infrastructure;

namespace Reservely.Gateway.IntegrationTests.Routing;

public sealed class GatewayRoutingTests
{
    [Fact]
    public async Task ProxiesKnownRouteToConfiguredCluster()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(cancellationToken);
        await using var factory = new ReservelyGatewayFactory(upstream.BaseAddress);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            "/api/flight/all?pageNumber=2&pageSize=5",
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var request = await response.Content.ReadFromJsonAsync<UpstreamRequest>(cancellationToken);
        Assert.NotNull(request);
        Assert.Equal("GET", request.Method);
        Assert.Equal("/api/flight/all", request.Path);
        Assert.Equal("?pageNumber=2&pageSize=5", request.QueryString);
    }

    [Fact]
    public async Task FlightClusterDoesNotExposeCommands()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var backend = await StubUpstream.StartAsync(ct);
        await using var inventory = await StubUpstream.StartAsync(ct);
        await using var gateway = new ReservelyGatewayFactory(backend.BaseAddress, inventory: inventory.BaseAddress);
        using var client = gateway.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/flight/all", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/internal/inventory/holds", null, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/flight/get/42", ct)).StatusCode);
        Assert.Equal(2, inventory.RequestCount);
        Assert.Equal(0, backend.RequestCount);
    }

    [Fact]
    public async Task RejectsUnknownRoute()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(cancellationToken);
        await using var factory = new ReservelyGatewayFactory(upstream.BaseAddress);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/not-routed", cancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, upstream.RequestCount);
    }

    [Fact]
    public async Task RewritesInternalCreationLocationToGatewayRoute()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(cancellationToken);
        upstream.CreatedLocationPath = "/api/flight/get/42";
        await using var factory = new ReservelyGatewayFactory(upstream.BaseAddress);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("Admin");
        using var content = JsonContent.Create(new { airline = "Test Air" });

        using var created = await client.PostAsync(
            "/api/flight/create",
            content,
            cancellationToken);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.NotNull(created.Headers.Location);
        Assert.False(
            created.Headers.Location.IsAbsoluteUri,
            $"Expected a relative Location but received {created.Headers.Location}.");
        Assert.Equal("/api/flight/get/42", created.Headers.Location.OriginalString);

        using var followed = await client.GetAsync(created.Headers.Location, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, followed.StatusCode);
    }
}
