using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Gateway.IntegrationTests.Infrastructure;
using Reservely.Inventory.Domain.Entities;
using Reservely.Inventory.Infrastructure.Persistence;
using Xunit;

namespace Reservely.Inventory.IntegrationTests;

public sealed class FlightFixture : IAsyncLifetime
{
    private StubUpstream issuer = null!;
    private WebApplicationFactory<Api.Program> inventoryHost = null!;

    public async ValueTask InitializeAsync()
    {
        issuer = await StubUpstream.StartAsync(TestContext.Current.CancellationToken);
    }

    public async Task ResetDatabaseAsync()
    {
        if (inventoryHost != null) await inventoryHost.DisposeAsync();
        inventoryHost = new InventoryFactory().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Jwt:AuthBaseAddress", issuer.BaseAddress.ToString());
            builder.UseSetting("Jwt:Issuer", "https://issuer.test");
            builder.UseSetting("Jwt:Audience", "test");
        });
        using var client = NewInventoryClient();
        var ct = TestContext.Current.CancellationToken;
        for (var attempt = 0; attempt < 30; attempt++)
        {
            using var ready = await client.GetAsync("/health/ready", ct);
            if (ready.IsSuccessStatusCode) return;
            await Task.Delay(100, ct);
        }
        throw new TimeoutException("Inventory failed to load test signing keys.");
    }

    public async ValueTask DisposeAsync()
    {
        if (inventoryHost != null) await inventoryHost.DisposeAsync();
        await issuer.DisposeAsync();
    }

    public HttpClient NewInventoryClient() => inventoryHost.CreateClient();
    internal IServiceScope CreateScope() => inventoryHost.Services.CreateScope();

    public async Task<int> AvailableAsync()
    {
        using var scope = inventoryHost.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<InventoryDbContext>().FlightClasses.SingleAsync()).AvailableSeats;
    }

    public async Task<(int DepartureId, int ArrivalId)> GetSeededAirportIdsAsync()
    {
        await using var scope = inventoryHost.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var airportIds = await dbContext.Airports
            .OrderBy(airport => airport.Id)
            .Select(airport => airport.Id)
            .Take(2)
            .ToArrayAsync();

        return (airportIds[0], airportIds[1]);
    }

    public async Task<int> CountFlightsAsync()
    {
        await using var scope = inventoryHost.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        return await dbContext.Flights.CountAsync();
    }

    public async Task<int> SeedFlightAsync(DateTime departureTime)
    {
        await using var scope = inventoryHost.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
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

}
