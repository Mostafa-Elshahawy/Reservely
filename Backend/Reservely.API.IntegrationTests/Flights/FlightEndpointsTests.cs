using System.Net;
using Reservely.Gateway.IntegrationTests.Infrastructure;
using System.Net.Http.Json;
using System.Text.Json;
using Reservely.API.IntegrationTests.Infrastructure;

namespace Reservely.API.IntegrationTests.Flights;

[Collection(nameof(ReservelyApiFactory))]
public sealed class FlightEndpointsTests(ReservelyApiFactory factory)
    : IClassFixture<ReservelyApiFactory>, IAsyncLifetime
{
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
    public async Task StaleEditCannotOverwriteHeldCapacity()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = factory.NewInventoryClient();
        var departure = DateTime.UtcNow.AddDays(3);
        var id = await factory.SeedFlightAsync(departure);
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User", subject: "owner");
        using var backend = factory.CreateClient();
        backend.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
        backend.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var booking = await backend.PostAsJsonAsync("/api/user/owner/userreservation/create",
            new { flightId = id, numberOfSeats = 2, flightClassType = 0, expectedPrice = 125.50m }, ct);
        Assert.Equal(HttpStatusCode.Created, booking.StatusCode);
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("Admin", write: true);
        Task<HttpResponseMessage> Edit(int totalSeats) => client.PatchAsJsonAsync($"/api/flight/update/{id}",
            new { departureTime = departure, arrivalTime = departure.AddHours(2), departureLounge = 3, arrivalLounge = 7,
                status = 0, flightClasses = new[] { new { classType = 0, totalSeats, availableSeats = 20, price = 125m } } }, ct);
        Assert.Equal(HttpStatusCode.Conflict, (await Edit(1)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Edit(21)).StatusCode);
        Assert.Equal(19, await factory.AvailableAsync());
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
