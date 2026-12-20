using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Reservely.Gateway.IntegrationTests.Infrastructure;
using Reservely.Inventory.Domain.Entities;
using Reservely.Inventory.Infrastructure.Persistence;
using Reservely.Inventory.Infrastructure.Seeding;
using Reservely.Reservation.Api.Health;
using Reservely.Reservation.Infrastructure.Persistence;

namespace Reservely.Reservation.IntegrationTests.Infrastructure;

public sealed class ReservationFactory : WebApplicationFactory<Reservely.Reservation.Api.Program>, IAsyncLifetime
{
    public string? LoseResponse { get; set; }
    private readonly string key = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    private WebApplicationFactory<Inventory.Api.Program> inventoryHost = null!;
    public HttpClient InventoryClient { get; private set; } = null!;
    internal IServiceProvider InventoryServices => inventoryHost.Services;
    internal string ExportKey { get; } = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    private sealed class LostResponseHandler(ReservationFactory factory) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (factory.LoseResponse == "before-send" && request.Method == HttpMethod.Post)
            {
                factory.LoseResponse = null;
                throw new HttpRequestException("Failed before sending.");
            }
            var result = await base.SendAsync(request, ct);
            if (factory.LoseResponse is string suffix && request.RequestUri!.AbsolutePath.EndsWith(suffix, StringComparison.Ordinal))
            {
                factory.LoseResponse = null;
                result.Dispose();
                throw new HttpRequestException("Response lost after commit.");
            }
            return result;
        }
    }

    public HttpClient NewInventoryClient() => inventoryHost.CreateClient();

    public async Task<int> AvailabilityEventCountAsync(CancellationToken ct)
    {
        await using var scope = inventoryHost.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        return await db.OutboxMessages.CountAsync(e => e.EventType == nameof(Reservely.Contracts.InventoryChangedV1), ct);
    }

    public async Task<int> AvailableAsync()
    {
        using var scope = inventoryHost.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<InventoryDbContext>().FlightClasses.SingleAsync()).AvailableSeats;
    }

    public Uri? AuthAddress { get; init; }
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly SemaphoreSlim _databaseLock = new(1, 1);
    private readonly TestDatabaseReadinessProbe _databaseReadinessProbe = new();
    private StubUpstream? _issuer;
    private HttpClient? _hostClient;

    public async ValueTask InitializeAsync()
    {
        await _connection.OpenAsync();
        if (AuthAddress == null) _issuer = await StubUpstream.StartAsync(TestContext.Current.CancellationToken);
        inventoryHost = new WebApplicationFactory<Inventory.Api.Program>().WithWebHostBuilder(builder =>
        {
            builder.UseUrls("http://127.0.0.1:0");
            builder.UseSetting("ConnectionStrings:Inventory", "Data Source=unused");
            builder.UseSetting("Internal:ReservationKey", key);
            builder.UseSetting("Internal:ExportKey", ExportKey);
            builder.UseSetting("Jwt:AuthBaseAddress", (AuthAddress ?? _issuer!.BaseAddress).ToString());
            builder.UseSetting("Jwt:Issuer", AuthAddress == null ? "https://issuer.test" : "https://gateway.test");
            builder.UseSetting("Jwt:Audience", AuthAddress == null ? "test" : "reservely-test");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<InventoryDbContext>>();
                services.AddDbContext<InventoryDbContext>(options => options.UseSqlite(_connection));
            });
        });
        inventoryHost.UseKestrel(0);
        InventoryClient = inventoryHost.CreateClient();
        _hostClient = CreateClient();

        await ResetDatabaseAsync();
        if (_issuer != null)
        {
            // Ordinary end-to-end tests need both key caches. Cold-start tests supply their own issuer.
            var ct = TestContext.Current.CancellationToken;
            using var inventoryReady = await InventoryClient.GetAsync("/health/ready", ct);
            inventoryReady.EnsureSuccessStatusCode();
            using var reservationReady = await _hostClient.GetAsync("/health/ready", ct);
            reservationReady.EnsureSuccessStatusCode();
        }
    }

    public async Task ResetDatabaseAsync()
    {
        await _databaseLock.WaitAsync();
        try
        {
            await using var scope = Services.CreateAsyncScope();
            await using var inventoryScope = inventoryHost.Services.CreateAsyncScope();
            var inventory = inventoryScope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            var reservation = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();

            await inventory.Database.EnsureDeletedAsync();
            await inventory.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            await reservation.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();

            await inventoryScope.ServiceProvider.GetRequiredService<IInventorySeeder>().SeedAsync();
        }
        finally
        {
            _databaseLock.Release();
        }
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

    public async Task<int> GetReservationIdForUserAsync(string userId)
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
        return await dbContext.Reservations
            .Where(reservation => reservation.UserId == userId)
            .Select(reservation => reservation.Id)
            .SingleAsync();
    }

    public async Task<int?> GetReservationStatusValueAsync(int reservationId)
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
        return await dbContext.Reservations
            .Where(reservation => reservation.Id == reservationId)
            .Select(reservation => (int?)reservation.ReservationStatus)
            .SingleOrDefaultAsync();
    }

    public void SetDatabaseReady(bool isReady) =>
        _databaseReadinessProbe.IsReady = isReady;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:ReservelyDB", "Data Source=unused");
        builder.UseSetting("Inventory:BaseAddress", InventoryClient.BaseAddress!.ToString());
        builder.UseSetting("Inventory:ReservationKey", key);
        builder.UseSetting("Jwt:AuthBaseAddress", (AuthAddress ?? _issuer!.BaseAddress).ToString());
        builder.UseSetting("Jwt:Issuer", AuthAddress == null ? "https://issuer.test" : "https://gateway.test");
        builder.UseSetting("Jwt:Audience", AuthAddress == null ? "test" : "reservely-test");
        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient("inventory").AddHttpMessageHandler(() => new LostResponseHandler(this));
            services.RemoveAll<DbContextOptions<ReservationDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<ReservationDbContext>>();
            services.AddDbContext<ReservationDbContext>(options =>
                options.UseSqlite(_connection));
            services.RemoveAll<IDatabaseReadinessProbe>();
            services.AddSingleton<IDatabaseReadinessProbe>(_databaseReadinessProbe);
        });
    }

    public override async ValueTask DisposeAsync()
    {
        _hostClient?.Dispose();
        if (inventoryHost != null) await inventoryHost.DisposeAsync();
        _databaseLock.Dispose();
        await _connection.DisposeAsync();
        await base.DisposeAsync();
        if (_issuer != null) await _issuer.DisposeAsync();
    }
}
