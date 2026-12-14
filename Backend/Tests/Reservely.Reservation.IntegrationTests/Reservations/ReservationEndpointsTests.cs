using System.Net;
using Reservely.Gateway.IntegrationTests.Infrastructure;
using System.Net.Http.Json;
using System.Text.Json;
using Reservely.Reservation.IntegrationTests.Infrastructure;

namespace Reservely.Reservation.IntegrationTests.Reservations;

[Collection(nameof(ReservationFactory))]
public sealed class ReservationEndpointsTests(ReservationFactory factory)
    : IClassFixture<ReservationFactory>, IAsyncLifetime
{
    [Fact]
    public async Task Create_ReturnsDurableFlightSnapshotValues()
    {
        using var client = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;
        var user = AuthorizeUser(client);
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));

        await CreateReservationAsync(client, user, flightId, cancellationToken);

        using var response = await client.GetAsync(
            $"/api/reservations",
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
    public async Task LegacyOwnerRouteIsGone()
    {
        using var client = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;
        var user = AuthorizeUser(client);

        using var response = await client.GetAsync(
            $"/api/user/not-{user}/userreservation/all",
            cancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetById_ReservationBelongsToAnotherUser_ReturnsNotFound()
    {
        using var ownerClient = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;
        var owner = AuthorizeUser(ownerClient);
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        var reservationId = await CreateReservationAsync(
            ownerClient,
            owner,
            flightId,
            cancellationToken);

        using var otherClient = factory.CreateClient();
        var other = AuthorizeUser(otherClient);

        using var response = await otherClient.GetAsync(
            $"/api/reservations/{reservationId}",
            cancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AdminGetById_ExistingReservation_ReturnsOk()
    {
        using var userClient = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;
        var owner = AuthorizeUser(userClient);
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        var reservationId = await CreateReservationAsync(
            userClient,
            owner,
            flightId,
            cancellationToken);

        using var adminClient = factory.CreateClient();
        adminClient.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("Admin");

        using var response = await adminClient.GetAsync(
            $"/api/admin/reservations/{reservationId}",
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Cancel_AfterFlightDeleted_ReturnsNoContent()
    {
        using var client = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;
        var user = AuthorizeUser(client);
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        var reservationId = await CreateReservationAsync(
            client,
            user,
            flightId,
            cancellationToken);
        using var admin = factory.NewInventoryClient();
        admin.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("Admin", write: true);
        using var deletion = await admin.DeleteAsync($"/api/flight/delete/{flightId}", cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, deletion.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/flight/get/{flightId}", cancellationToken)).StatusCode);

        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var response = await client.PatchAsync(
            $"/api/reservations/{reservationId}/cancel",
            null,
            cancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(2, await factory.GetReservationStatusValueAsync(reservationId));
        Assert.Equal(20, await factory.AvailableAsync());
    }

    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<int> CreateReservationAsync(
        HttpClient client,
        string userId,
        int flightId,
        CancellationToken cancellationToken)
    {
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var response = await client.PostAsJsonAsync(
            $"/api/reservations",
            new
            {
                numberOfSeats = 2,
                flightId,
                flightClassType = 0, expectedPrice = 125.50m
            },
            cancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await factory.GetReservationIdForUserAsync(userId);
    }

    private static string AuthorizeUser(HttpClient client)
    {
        var id = Guid.NewGuid().ToString();
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User", subject: id);
        return id;
    }

    [Fact]
    public async Task DualRoleDoesNotWidenOwnerScope()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/reservations", ct)).StatusCode);
        var owner = AuthorizeUser(client);
        var flight = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        await CreateReservationAsync(client, owner, flight, ct);
        var id = await factory.GetReservationIdForUserAsync(owner);
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User", subject: "different", dual: true);
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        Assert.Equal("[]", await client.GetStringAsync($"/api/reservations?userId={owner}", ct));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PatchAsync($"/api/reservations/{id}/cancel", null, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/admin/reservations/{id}", ct)).StatusCode);
        Assert.Equal(18, await factory.AvailableAsync());
    }
}
