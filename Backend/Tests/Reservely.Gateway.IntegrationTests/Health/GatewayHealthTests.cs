using System.Net;
using Reservely.Gateway.IntegrationTests.Infrastructure;

namespace Reservely.Gateway.IntegrationTests.Health;

public sealed class GatewayHealthTests
{
    [Fact]
    public async Task LivenessRemainsHealthyWhenUpstreamIsUnavailable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(cancellationToken);
        upstream.IsReady = false;
        await using var factory = new ReservelyGatewayFactory(upstream.BaseAddress);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/live", cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AuthReadinessAndDiscovery()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await StubUpstream.StartAsync(ct);
        await using var auth = await StubUpstream.StartAsync(ct);
        auth.IsReady = false;
        await using var factory = new ReservelyGatewayFactory(api.BaseAddress, auth: auth.BaseAddress);
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/.well-known/openid-configuration", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/.well-known/jwks.json", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/.well-known/other", ct)).StatusCode);
    }

    [Fact]
    public async Task InvalidMetadataBlocksReadinessButDiscoveryRemainsPublic()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await StubUpstream.StartAsync(ct);
        await using var auth = await StubUpstream.StartAsync(ct);
        auth.MetadataIssuer = "https://other.test";
        await using var inventory = await StubUpstream.StartAsync(ct);
        await using var factory = new ReservelyGatewayFactory(api.BaseAddress, auth: auth.BaseAddress, inventory: inventory.BaseAddress);
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready", ct)).StatusCode);
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/.well-known/jwks.json", ct)).StatusCode);
        Assert.Equal(1, auth.RequestCount);
        Assert.Equal(1, api.RequestCount);
        Assert.Equal(1, inventory.RequestCount);
    }

    [Fact]
    public async Task ReadinessReflectsUpstreamHealth()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(cancellationToken);
        upstream.IsReady = false;
        await using var factory = new ReservelyGatewayFactory(upstream.BaseAddress);
        using var client = factory.CreateClient();

        using var unavailableResponse = await client.GetAsync("/health/ready", cancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailableResponse.StatusCode);

        upstream.IsReady = true;
        using var healthyResponse = await client.GetAsync("/health/ready", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, healthyResponse.StatusCode);
    }
}
