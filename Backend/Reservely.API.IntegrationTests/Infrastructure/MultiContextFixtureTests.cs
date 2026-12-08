using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Auth.Infrastructure.Persistence;
using Reservely.Infrastructure.ApplicationContext;
using Reservely.Inventory.Domain.Repositories;
using Reservely.Inventory.Infrastructure.Persistence;
using Reservely.Reservation.Domain.Repositories;
using Reservely.Reservation.Infrastructure.Persistence;

namespace Reservely.API.IntegrationTests.Infrastructure;

public sealed class MultiContextFixtureTests(ReservelyApiFactory factory)
    : IClassFixture<ReservelyApiFactory>, IAsyncLifetime
{
    [Fact]
    public async Task MultiContext_RegisterFlightAndReservationShareOneDatabase()
    {
        using var client = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;
        var email = TestData.UniqueEmail("multi-context");
        using var register = await client.PostAsJsonAsync("/api/auth/register", new
        {
            firstName = "Multi",
            lastName = "Context",
            email,
            password = "Test123!"
        }, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, register.StatusCode);
        using var body = JsonDocument.Parse(
            await register.Content.ReadAsStringAsync(cancellationToken));
        var userId = body.RootElement.GetProperty("user").GetProperty("id").GetString()!;
        var token = body.RootElement.GetProperty("token").GetString()!;

        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);
        using var reservation = await client.PostAsJsonAsync(
            $"/api/user/{userId}/userreservation/create",
            new { numberOfSeats = 1, flightId, flightClassType = 0 },
            cancellationToken);
        Assert.Equal(HttpStatusCode.Created, reservation.StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var reservationContext = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
        Assert.Equal(1, await auth.Users.CountAsync(cancellationToken));
        Assert.Equal(1, await inventory.Flights.CountAsync(cancellationToken));
        Assert.Equal(1, await reservationContext.Reservations.CountAsync(cancellationToken));
        Assert.Null(scope.ServiceProvider.GetService<ReservelyDBContext>());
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
