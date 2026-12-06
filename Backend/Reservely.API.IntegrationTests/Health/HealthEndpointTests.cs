using System.Net;
using Reservely.API.IntegrationTests.Infrastructure;

namespace Reservely.API.IntegrationTests.Health;

public sealed class HealthEndpointTests(ReservelyApiFactory factory)
    : IClassFixture<ReservelyApiFactory>
{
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
}
