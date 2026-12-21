using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using System.Net;
using Reservely.Gateway.IntegrationTests.Infrastructure;

namespace Reservely.Gateway.IntegrationTests.Health;

public sealed class GatewayHealthTests
{
    [Fact]
    public async Task ProductionRequiresSecureReservationOrigin()
    {
        await using var factory = new ReservelyGatewayFactory(new Uri("http://reservation.test"),
            auth: new Uri("https://auth.test"), inventory: new Uri("https://inventory.test"))
            .WithWebHostBuilder(b => b.UseEnvironment("Production"));
        Assert.Contains("HTTPS", Assert.Throws<InvalidOperationException>(() => factory.CreateClient()).Message);
    }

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
        await using var search = await StubUpstream.StartAsync(cancellationToken);
        search.IsReady = false;
        await using var factory = new ReservelyGatewayFactory(upstream.BaseAddress, search: search.BaseAddress);
        using var client = factory.CreateClient();

        using var unavailableResponse = await client.GetAsync("/health/ready", cancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailableResponse.StatusCode);

        upstream.IsReady = true;
        // Signing key discovery can still be in flight on a cold host.
        for (var attempt = 0; attempt < 30; attempt++)
        {
            using var healthyResponse = await client.GetAsync("/health/ready", cancellationToken);
            if (healthyResponse.StatusCode == HttpStatusCode.OK)
            {
                Assert.Equal(0, search.RequestCount);
                return;
            }
            await Task.Delay(100, cancellationToken);
        }
        Assert.Fail("Gateway readiness did not recover.");
    }
}
