using System.Net;
using Reservely.Gateway.IntegrationTests.Infrastructure;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Reservely.Inventory.IntegrationTests;

[Collection(nameof(FlightFixture))]
public sealed class FlightEndpointsTests(FlightFixture factory)
    : IClassFixture<FlightFixture>, IAsyncLifetime
{
    [Fact]
    public async Task RetiredAvailabilityReturnsNotFound()
    {
        using var client = factory.NewInventoryClient();
        using var response = await client.GetAsync("/api/flight/searchAvailability", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task CreateFlight_AnonymousRequest_ReturnsUnauthorized()
    {
        using var client = factory.NewInventoryClient();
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

    [Theory]
    [InlineData("Admin", false, HttpStatusCode.Forbidden)]
    [InlineData("User", true, HttpStatusCode.Forbidden)]
    [InlineData("Admin", true, HttpStatusCode.NoContent)]
    public async Task DeleteFlightRequiresAdminAndScope(string role, bool write, HttpStatusCode expected)
    {
        using var client = factory.NewInventoryClient();
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer(role, write: write);
        var id = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(1));
        using var response = await client.DeleteAsync($"/api/flight/delete/{id}", TestContext.Current.CancellationToken);
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task PartialEditsPreserveStatusAndCapacity()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = factory.NewInventoryClient();
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("Admin", write: true);
        int id = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        var path = $"/api/flight/update/{id}";
        Assert.Equal(HttpStatusCode.NoContent, (await client.PatchAsJsonAsync(path, new { status = 1 }, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PatchAsJsonAsync(path, new { departureLounge = 4 }, ct)).StatusCode);
        var flight = await client.GetFromJsonAsync<JsonElement>($"/api/flight/get/{id}", ct);
        Assert.Equal("Delayed", flight.GetProperty("status").GetString());
        Assert.Equal(20, await factory.AvailableAsync());
    }

    [Fact]
    public async Task GetAll_AnonymousRequest_ReturnsOk()
    {
        using var client = factory.NewInventoryClient();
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
