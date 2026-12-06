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
