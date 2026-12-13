using System.Net;
using Reservely.API.IntegrationTests.Infrastructure;
using Reservely.Gateway.IntegrationTests.Infrastructure;

namespace Reservely.API.IntegrationTests.Health;

[Collection(nameof(ReservelyApiFactory))]
public sealed class HealthEndpointTests(ReservelyApiFactory factory)
    : IClassFixture<ReservelyApiFactory>
{
    [Fact]
    public async Task ColdStartWithoutSigningKeysIsLiveButNotReady()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var auth = await StubUpstream.StartAsync(ct);
        auth.MetadataIssuer = "https://gateway.test";
        auth.MetadataUnavailable = true;
        await using var cold = new ReservelyApiFactory { AuthAddress = auth.BaseAddress };
        await cold.InitializeAsync();
        using var client = cold.CreateClient();

        using var live = await client.GetAsync("/health/live", ct);
        using var ready = await client.GetAsync("/health/ready", ct);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task HealthEndpoint_ReturnsOk(string path)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            path,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ReadinessFollowsDatabaseAvailabilityWhileLivenessStaysHealthy()
    {
        using var client = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;

        try
        {
            factory.SetDatabaseReady(false);

            using var liveDuringOutage = await client.GetAsync("/health/live", cancellationToken);
            using var readyDuringOutage = await client.GetAsync("/health/ready", cancellationToken);

            Assert.Equal(HttpStatusCode.OK, liveDuringOutage.StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, readyDuringOutage.StatusCode);

            factory.SetDatabaseReady(true);
            using var readyAfterRecovery = await client.GetAsync("/health/ready", cancellationToken);

            Assert.Equal(HttpStatusCode.OK, readyAfterRecovery.StatusCode);
        }
        finally
        {
            factory.SetDatabaseReady(true);
        }
    }
}
