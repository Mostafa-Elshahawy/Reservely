using System.Net;
using System.Text.Json;
using Reservely.API.IntegrationTests.Infrastructure;

namespace Reservely.API.IntegrationTests.Flights;

public sealed class FlightEndpointsTests(ReservelyApiFactory factory)
    : IClassFixture<ReservelyApiFactory>
{
    [Fact]
    public async Task GetAll_AnonymousRequest_ReturnsOk()
    {
        using var client = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;

        using var response = await client.GetAsync(
            "/api/flight/all?pageNumber=1&pageSize=10",
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.False(string.IsNullOrWhiteSpace(body));
        using var _ = JsonDocument.Parse(body);
    }
}
