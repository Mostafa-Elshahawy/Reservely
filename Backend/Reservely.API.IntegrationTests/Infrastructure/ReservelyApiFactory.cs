using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Reservely.API;
using Reservely.Auth.Domain.Entities;
using Reservely.Inventory.Domain.Entities;
using Reservely.Infrastructure.ApplicationContext;
using Reservely.Infrastructure.Health;
using Reserverly.Domain.Constants;

namespace Reservely.API.IntegrationTests.Infrastructure;

public sealed class ReservelyApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly SemaphoreSlim _databaseLock = new(1, 1);
    private readonly TestDatabaseReadinessProbe _databaseReadinessProbe = new();
    private HttpClient? _hostClient;

    public async ValueTask InitializeAsync()
    {
        await _connection.OpenAsync();
        _hostClient = CreateClient();

        await ResetDatabaseAsync();
    }

    public async Task ResetDatabaseAsync()
    {
        await _databaseLock.WaitAsync();
        try
        {
            await using var scope = Services.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<ReservelyDBContext>();

            await dbContext.Database.EnsureDeletedAsync();
            await dbContext.Database.EnsureCreatedAsync();

            dbContext.Roles.AddRange(
                CreateRole(UserRoles.User),
                CreateRole(UserRoles.Admin));
            dbContext.Airports.AddRange(
                new Airport
                {
                    Name = "Cairo International Airport",
                    City = "Cairo",
                    Country = "Egypt",
                    Gates = 20
                },
                new Airport
                {
                    Name = "Heathrow Airport",
                    City = "London",
                    Country = "UK",
                    Gates = 18
                });

            await dbContext.SaveChangesAsync();
        }
        finally
        {
            _databaseLock.Release();
        }
    }

    public async Task<(int DepartureId, int ArrivalId)> GetSeededAirportIdsAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ReservelyDBContext>();
        var airportIds = await dbContext.Airports
            .OrderBy(airport => airport.Id)
            .Select(airport => airport.Id)
            .Take(2)
            .ToArrayAsync();

        return (airportIds[0], airportIds[1]);
    }

    public async Task<int> CountFlightsAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ReservelyDBContext>();
        return await dbContext.Flights.CountAsync();
    }

    public async Task<int> SeedFlightAsync(DateTime departureTime)
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ReservelyDBContext>();
        var airportIds = await dbContext.Airports
            .OrderBy(airport => airport.Id)
            .Select(airport => airport.Id)
            .Take(2)
            .ToArrayAsync();
        var flight = new Flight
        {
            Airline = "Snapshot Air",
            FlightNumber = "SA200",
            DepartureLounge = 3,
            ArrivalLounge = 7,
            DepartureTime = departureTime,
            ArrivalTime = departureTime.AddHours(2),
            DepartureAirportId = airportIds[0],
            ArrivalAirportId = airportIds[1],
            FlightClasses =
            [
                new FlightClass
                {
                    ClassType = FlightClassType.Economy,
                    TotalSeats = 20,
                    AvailableSeats = 20,
                    Price = 125.50m
                }
            ]
        };

        dbContext.Flights.Add(flight);
        await dbContext.SaveChangesAsync();
        return flight.Id;
    }

    public async Task<int> GetReservationIdForUserAsync(string userId)
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ReservelyDBContext>();
        return await dbContext.Reservations
            .Where(reservation => reservation.UserId == userId)
            .Select(reservation => reservation.Id)
            .SingleAsync();
    }

    public async Task<int?> GetReservationStatusValueAsync(int reservationId)
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ReservelyDBContext>();
        return await dbContext.Reservations
            .Where(reservation => reservation.Id == reservationId)
            .Select(reservation => (int?)reservation.ReservationStatus)
            .SingleOrDefaultAsync();
    }

    public async Task DeleteFlightAsync(int flightId)
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ReservelyDBContext>();
        var flight = await dbContext.Flights.SingleAsync(item => item.Id == flightId);
        dbContext.Flights.Remove(flight);
        await dbContext.SaveChangesAsync();
    }

    public async Task PromoteToAdminAsync(string email)
    {
        await using var scope = Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var user = await userManager.FindByEmailAsync(email)
            ?? throw new InvalidOperationException($"Missing test user {email}.");
        await userManager.AddToRoleAsync(user, UserRoles.Admin);
    }

    public void SetDatabaseReady(bool isReady) =>
        _databaseReadinessProbe.IsReady = isReady;

    private static IdentityRole CreateRole(string name) => new(name)
    {
        NormalizedName = name.ToUpperInvariant()
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Secret"] = "integration-tests-only-signing-key-32-characters-minimum",
                ["Jwt:Issuer"] = "Reservely.IntegrationTests",
                ["Jwt:Audience"] = "Reservely.IntegrationTests"
            });
        });
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<ReservelyDBContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<ReservelyDBContext>>();
            services.AddDbContext<ReservelyDBContext>(options =>
                options.UseSqlite(_connection));
            services.RemoveAll<IDatabaseReadinessProbe>();
            services.AddSingleton<IDatabaseReadinessProbe>(_databaseReadinessProbe);
        });
    }

    public override async ValueTask DisposeAsync()
    {
        _hostClient?.Dispose();
        _databaseLock.Dispose();
        await _connection.DisposeAsync();
        await base.DisposeAsync();
    }
}
