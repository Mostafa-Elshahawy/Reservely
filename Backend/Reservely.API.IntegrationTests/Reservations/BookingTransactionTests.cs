using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reservely.API.IntegrationTests.Infrastructure;
using Reservely.Inventory.Infrastructure.Persistence;
using Reservely.Reservation.Infrastructure.Persistence;
using Reserverly.Application.Reservations.Transactions;
using ReservationEntity = Reservely.Reservation.Domain.Entities.Reservation;
using ReservationStatus = Reservely.Reservation.Domain.Entities.ReservationStatus;

namespace Reservely.API.IntegrationTests.Reservations;

[Collection(nameof(ReservelyApiFactory))]
public sealed class BookingTransactionTests(ReservelyApiFactory factory)
    : IClassFixture<ReservelyApiFactory>, IAsyncLifetime
{
    [Fact]
    public async Task InventoryFailure_RollsBackSeatChange()
    {
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        await using var scope = factory.Services.CreateAsyncScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var reservations = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
        var coordinator = scope.ServiceProvider
            .GetRequiredService<IBookingTransactionCoordinator>();
        var cancellationToken = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<BookingTestException>(() => coordinator.ExecuteAsync<int>(
            async token =>
            {
                var flightClass = await inventory.FlightClasses
                    .SingleAsync(item => item.FlightId == flightId, token);
                flightClass.AvailableSeats -= 2;
                await inventory.SaveChangesAsync(token);
                throw new BookingTestException();
            },
            cancellationToken));

        inventory.ChangeTracker.Clear();
        reservations.ChangeTracker.Clear();
        Assert.Equal(
            20,
            await inventory.FlightClasses
                .Where(item => item.FlightId == flightId)
                .Select(item => item.AvailableSeats)
                .SingleAsync(cancellationToken));
        Assert.Equal(0, await reservations.Reservations.CountAsync(cancellationToken));
    }

    [Fact]
    public async Task ReservationFailure_RollsBackInsertedReservation()
    {
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        await using var scope = factory.Services.CreateAsyncScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var reservations = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
        var coordinator = scope.ServiceProvider
            .GetRequiredService<IBookingTransactionCoordinator>();
        var cancellationToken = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<BookingTestException>(() => coordinator.ExecuteAsync<int>(
            async token =>
            {
                reservations.Reservations.Add(CreateReservation(flightId));
                await reservations.SaveChangesAsync(token);
                throw new BookingTestException();
            },
            cancellationToken));

        inventory.ChangeTracker.Clear();
        reservations.ChangeTracker.Clear();
        Assert.Equal(0, await reservations.Reservations.CountAsync(cancellationToken));
        Assert.Equal(
            20,
            await inventory.FlightClasses
                .Where(item => item.FlightId == flightId)
                .Select(item => item.AvailableSeats)
                .SingleAsync(cancellationToken));
    }

    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static ReservationEntity CreateReservation(int flightId) => new()
    {
        UserId = "transaction-test-user",
        NumberOfSeats = 2,
        ReservationStatus = ReservationStatus.Pending,
        FlightId = flightId,
        CabinClassCode = "Economy",
        PricePerSeat = 125.50m,
        Airline = "Snapshot Air",
        FlightNumber = "SA200",
        FlightStatusCode = "Scheduled",
        DepartureLounge = 3,
        ArrivalLounge = 7,
        DepartureTime = DateTime.UtcNow.AddDays(3),
        ArrivalTime = DateTime.UtcNow.AddDays(3).AddHours(2),
        DepartureAirportName = "Cairo International Airport",
        ArrivalAirportName = "Heathrow Airport",
        DepartureCity = "Cairo",
        DepartureCountry = "Egypt",
        ArrivalCity = "London",
        ArrivalCountry = "UK"
    };

    private sealed class BookingTestException : Exception;
}
