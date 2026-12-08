using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Reservely.API.IntegrationTests.Infrastructure;

namespace Reservely.API.IntegrationTests.Reservations;

public sealed class ReservationEndpointsTests(ReservelyApiFactory factory)
    : IClassFixture<ReservelyApiFactory>, IAsyncLifetime
{
    private const string Password = "Test123!";

    [Fact]
    public async Task Create_ReturnsDurableFlightSnapshotValues()
    {
        using var client = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;
        var user = await RegisterAsync(client, "snapshot", cancellationToken);
        Authorize(client, user.Token);
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));

        await CreateReservationAsync(client, user.Id, flightId, cancellationToken);

        using var response = await client.GetAsync(
            $"/api/user/{user.Id}/userreservation/all",
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken));
        var reservation = Assert.Single(body.RootElement.EnumerateArray());
        Assert.Equal("Snapshot Air", reservation.GetProperty("airline").GetString());
        Assert.Equal("SA200", reservation.GetProperty("flightNumber").GetString());
        Assert.Equal("Scheduled", reservation.GetProperty("status").GetString());
        Assert.Equal("02:00", reservation.GetProperty("duration").GetString());
        Assert.Equal(3, reservation.GetProperty("departureLounge").GetInt32());
        Assert.Equal(7, reservation.GetProperty("arrivalLounge").GetInt32());
        Assert.Equal("Cairo International Airport", reservation.GetProperty("departureAirport").GetString());
        Assert.Equal("Heathrow Airport", reservation.GetProperty("arrivalAirport").GetString());
        Assert.Equal("Cairo", reservation.GetProperty("departureCity").GetString());
        Assert.Equal("Egypt", reservation.GetProperty("departureCountry").GetString());
        Assert.Equal("London", reservation.GetProperty("arrivalCity").GetString());
        Assert.Equal("UK", reservation.GetProperty("arrivalCountry").GetString());
    }

    [Fact]
    public async Task GetAll_RouteUserDoesNotMatchToken_ReturnsForbidden()
    {
        using var client = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;
        var user = await RegisterAsync(client, "route-mismatch", cancellationToken);
        Authorize(client, user.Token);

        using var response = await client.GetAsync(
            $"/api/user/not-{user.Id}/userreservation/all",
            cancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task GetById_ReservationBelongsToAnotherUser_ReturnsNotFound()
    {
        using var ownerClient = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;
        var owner = await RegisterAsync(ownerClient, "owner", cancellationToken);
        Authorize(ownerClient, owner.Token);
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        var reservationId = await CreateReservationAsync(
            ownerClient,
            owner.Id,
            flightId,
            cancellationToken);

        using var otherClient = factory.CreateClient();
        var other = await RegisterAsync(otherClient, "other", cancellationToken);
        Authorize(otherClient, other.Token);

        using var response = await otherClient.GetAsync(
            $"/api/user/{other.Id}/userreservation/{reservationId}",
            cancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AdminGetById_ExistingReservation_ReturnsOk()
    {
        using var userClient = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;
        var owner = await RegisterAsync(userClient, "admin-read-owner", cancellationToken);
        Authorize(userClient, owner.Token);
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        var reservationId = await CreateReservationAsync(
            userClient,
            owner.Id,
            flightId,
            cancellationToken);

        using var adminClient = factory.CreateClient();
        var admin = await RegisterAsync(adminClient, "admin", cancellationToken);
        await factory.PromoteToAdminAsync(admin.Email);
        var adminToken = await LoginAsync(adminClient, admin.Email, cancellationToken);
        Authorize(adminClient, adminToken);

        using var response = await adminClient.GetAsync(
            $"/api/reservation/{reservationId}",
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Cancel_AfterFlightDeleted_ReturnsNoContent()
    {
        using var client = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;
        var user = await RegisterAsync(client, "deleted-flight", cancellationToken);
        Authorize(client, user.Token);
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        var reservationId = await CreateReservationAsync(
            client,
            user.Id,
            flightId,
            cancellationToken);
        await factory.DeleteFlightAsync(flightId);

        using var response = await client.PatchAsync(
            $"/api/user/{user.Id}/userreservation/cancel/{reservationId}",
            null,
            cancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(2, await factory.GetReservationStatusValueAsync(reservationId));
    }

    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<int> CreateReservationAsync(
        HttpClient client,
        string userId,
        int flightId,
        CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(
            $"/api/user/{userId}/userreservation/create",
            new
            {
                numberOfSeats = 2,
                flightId,
                flightClassType = 0
            },
            cancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await factory.GetReservationIdForUserAsync(userId);
    }

    private static async Task<RegisteredUser> RegisterAsync(
        HttpClient client,
        string prefix,
        CancellationToken cancellationToken)
    {
        var email = TestData.UniqueEmail(prefix);
        using var response = await client.PostAsJsonAsync("/api/auth/register", new
        {
            firstName = "Reservation",
            lastName = "Tester",
            email,
            password = Password
        }, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken));
        return new RegisteredUser(
            body.RootElement.GetProperty("user").GetProperty("id").GetString()!,
            email,
            body.RootElement.GetProperty("token").GetString()!);
    }

    private static async Task<string> LoginAsync(
        HttpClient client,
        string email,
        CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/login", new
        {
            email,
            password = Password
        }, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken));
        return body.RootElement.GetProperty("token").GetString()!;
    }

    private static void Authorize(HttpClient client, string token) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    private sealed record RegisteredUser(string Id, string Email, string Token);
}
