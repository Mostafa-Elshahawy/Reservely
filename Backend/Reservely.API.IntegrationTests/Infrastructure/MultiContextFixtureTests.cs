using System.Net;
using Reservely.Gateway.IntegrationTests.Infrastructure;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Inventory.Domain.Repositories;
using Reservely.Inventory.Infrastructure.Persistence;
using Reservely.Reservation.Domain.Repositories;
using Reservely.Reservation.Infrastructure.Persistence;

namespace Reservely.API.IntegrationTests.Infrastructure;

[Collection(nameof(ReservelyApiFactory))]
public sealed class MultiContextFixtureTests(ReservelyApiFactory factory)
    : IClassFixture<ReservelyApiFactory>, IAsyncLifetime
{
    [Fact]
    public async Task MultiContext_FlightAndReservationShareOneDatabase()
    {
        using var client = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;
        var userId = Guid.NewGuid().ToString();
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User", subject: userId);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var reservation = await client.PostAsJsonAsync(
            $"/api/user/{userId}/userreservation/create",
            new { numberOfSeats = 1, flightId, flightClassType = 0, expectedPrice = 125.50m },
            cancellationToken);
        Assert.Equal(HttpStatusCode.Created, reservation.StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var reservationContext = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
        Assert.Equal(1, await inventory.Flights.CountAsync(cancellationToken));
        Assert.Equal(1, await reservationContext.Reservations.CountAsync(cancellationToken));
        Assert.Equal(
            "Reservely.Inventory.Infrastructure.Repositories",
            scope.ServiceProvider.GetRequiredService<IFlightRepository>().GetType().Namespace);
        Assert.Equal(
            "Reservely.Reservation.Infrastructure.Repositories",
            scope.ServiceProvider.GetRequiredService<IReservationRepository>().GetType().Namespace);
    }

    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
