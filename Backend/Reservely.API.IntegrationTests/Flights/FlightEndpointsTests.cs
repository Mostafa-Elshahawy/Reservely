using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Reservely.API.IntegrationTests.Infrastructure;

namespace Reservely.API.IntegrationTests.Flights;

public sealed class FlightEndpointsTests(ReservelyApiFactory factory)
    : IClassFixture<ReservelyApiFactory>, IAsyncLifetime
{
    [Fact]
    public async Task CreateFlight_AnonymousRequest_ReturnsUnauthorized()
    {
        using var client = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;
        var (departureId, arrivalId) = await factory.GetSeededAirportIdsAsync();
        var departureTime = DateTime.UtcNow.AddDays(1);

        using var response = await client.PostAsJsonAsync("/api/flight/create", new
        {
            airline = "Test Air",
            flightNumber = "TA100",
            departureLounge = 1,
            arrivalLounge = 2,
            departureTime,
            arrivalTime = departureTime.AddHours(2),
            departureAirportId = departureId,
            arrivalAirportId = arrivalId,
            flightClasses = new[]
            {
                new
                {
                    classType = 0,
                    totalSeats = 20,
                    availableSeats = 20,
                    price = 100m
                }
            }
        }, cancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await factory.CountFlightsAsync());
    }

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

    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
