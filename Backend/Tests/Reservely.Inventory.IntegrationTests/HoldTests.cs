using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Reservely.Inventory.Domain.Entities;
using Reservely.Inventory.Infrastructure.Holds;
using Reservely.Inventory.Infrastructure.Persistence;
using Xunit;

namespace Reservely.Inventory.IntegrationTests;

public abstract class HoldFixture : IAsyncLifetime
{
    protected readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private readonly SqliteConnection connection = new("Data Source=:memory:");
    protected InventoryDbContext Db = null!;
    protected HoldStore Store = null!;
    protected readonly TestClock Clock = new();
    protected CreateHold Request => new(Guid.NewGuid(), 1, "economy", 2, 50m, Clock.Now.AddMinutes(5));

    public sealed class TestClock : TimeProvider
    {
        public DateTime Now = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public async ValueTask InitializeAsync()
    {
        await connection.OpenAsync(Ct);
        Db = new(new DbContextOptionsBuilder<InventoryDbContext>().UseSqlite(connection).Options);
        await Db.Database.EnsureCreatedAsync(Ct);
        Db.Add(new Flight
        {
            Airline = "Air", FlightNumber = "A1", DepartureTime = Clock.Now.AddDays(2),
            ArrivalTime = Clock.Now.AddDays(3),
            DepartureAirport = new Airport { Name = "CAI", City = "Cairo", Country = "Egypt" },
            ArrivalAirport = new Airport { Name = "LHR", City = "London", Country = "UK" },
            FlightClasses = [new() { AvailableSeats = 2, TotalSeats = 2, Price = 50m }]
        });
        await Db.SaveChangesAsync(Ct);
        Db.ChangeTracker.Clear();
        Store = new HoldStore(Db, Clock, new HoldSettings());
    }

    public async ValueTask DisposeAsync()
    {
        await Db.DisposeAsync();
        await connection.DisposeAsync();
    }

}

public sealed class HoldTests : HoldFixture
{
    [Fact]
    public async Task AllocateOnceAndRejectConflictingRetry()
    {
        var request = Request;
        var first = await Store.CreateAsync(request, Ct);
        Assert.Equal("active", first.State);
        Assert.Equal(Clock.Now.AddMinutes(5), first.ExpiresAtUtc);
        Assert.Equal("CAI", first.Snapshot!.DepartureAirportName);
        Assert.Equal(first.HoldId, (await Store.CreateAsync(request, Ct)).HoldId);
        Assert.Equal("key_conflict", (await Store.CreateAsync(request with { SeatCount = 1 }, Ct)).Code);
        Assert.Equal("sold_out", (await Store.CreateAsync(Request, Ct)).Code);
        Assert.Equal(0, (await Db.FlightClasses.AsNoTracking().SingleAsync(Ct)).AvailableSeats);
    }

    [Fact]
    public async Task RejectInvalidOrLateRequestsAndRememberRejections()
    {
        Assert.Equal("invalid", (await Store.CreateAsync(Request with { SeatCount = 0 }, Ct)).Code);
        Assert.Equal("unavailable", (await Store.CreateAsync(Request with { ClassCode = "business" }, Ct)).Code);
        Assert.Equal("price_changed", (await Store.CreateAsync(Request with { ExpectedPrice = 60 }, Ct)).Code);
        var late = Request;
        Clock.Now = late.AcceptBeforeUtc;
        Assert.Equal("request_expired", (await Store.CreateAsync(late, Ct)).Code);
        Clock.Now = Clock.Now.AddMinutes(-1);
        Assert.Equal("request_expired", (await Store.CreateAsync(late, Ct)).Code);
        Clock.Now = DateTime.SpecifyKind((await Db.Flights.SingleAsync(Ct)).DepartureTime.AddHours(-4), DateTimeKind.Utc);
        Assert.Equal("cutoff", (await Store.CreateAsync(Request, Ct)).Code);
        Assert.Equal(2, (await Db.FlightClasses.SingleAsync(Ct)).AvailableSeats);
    }
}
