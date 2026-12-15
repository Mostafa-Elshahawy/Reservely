using System.Net;
using System.Net.Http.Json;
using System.Threading.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Inventory.Domain.Entities;
using Reservely.Inventory.Infrastructure.Holds;
using Reservely.Inventory.Infrastructure.Persistence;
using Xunit;

namespace Reservely.Inventory.IntegrationTests;

public sealed class CommandTests
{
    [Fact]
    public async Task FullFlightQueueReturnsUnavailableWithoutWritingAHold()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new InventoryFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Inventory-Key", factory.ReservationKey);
        var limiter = factory.Services.GetRequiredService<PartitionedRateLimiter<int>>();
        using var occupied = limiter.AttemptAcquire(1);
        using var queued = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = Enumerable.Range(0, 1024)
            .Select(_ => limiter.AcquireAsync(1, cancellationToken: queued.Token).AsTask()).ToArray();
        try
        {
            Assert.Equal(1024, limiter.GetStatistics(1)!.CurrentQueuedCount);
            var command = new CreateHold(Guid.NewGuid(), 1, "economy", 1, 15, DateTime.UtcNow.AddMinutes(5));
            using var response = await client.PostAsJsonAsync("/internal/inventory/holds", command, ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            using var scope = factory.Services.CreateScope();
            Assert.Empty(scope.ServiceProvider.GetRequiredService<InventoryDbContext>().SeatHolds);
        }
        finally
        {
            await queued.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(pending));
        }
    }

    [Fact]
    public async Task BusyFlightQueuesBeforeSqlAndDoesNotBlockOtherFlights()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new InventoryFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Inventory-Key", factory.ReservationKey);
        var limiter = factory.Services.GetRequiredService<PartitionedRateLimiter<int>>();
        const string path = "/internal/inventory/holds";
        var command = new CreateHold(Guid.NewGuid(), 1, "economy", 1, 15, DateTime.UtcNow.AddMinutes(5));
        Task<HttpResponseMessage> waiting;
        using (var occupied = limiter.AttemptAcquire(1))
        {
            Assert.True(occupied.IsAcquired);
            waiting = client.PostAsJsonAsync(path, command, ct);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            while (limiter.GetStatistics(1)!.CurrentQueuedCount == 0 && !waiting.IsCompleted)
                await Task.Delay(10, deadline.Token);
            Assert.False(waiting.IsCompleted);
            var other = command with { FlightId = 2, ReservationId = Guid.NewGuid() };
            using var independent = await client.PostAsJsonAsync(path, other, deadline.Token);
            Assert.Equal(HttpStatusCode.NotFound, independent.StatusCode);
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            Assert.Null(await db.SeatHolds.FindAsync([command.ReservationId], ct));
        }
        using var response = await waiting;
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(1, limiter.GetStatistics(1)!.CurrentAvailablePermits);
    }

    [Fact]
    public async Task InternalCommandsRequireReservationKeyAndExplicitRelease()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new InventoryFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        db.Flights.Add(new Flight
        {
            Airline = "Air", FlightNumber = "A1", DepartureAirportId = 1, ArrivalAirportId = 2,
            DepartureTime = DateTime.UtcNow.AddDays(2), ArrivalTime = DateTime.UtcNow.AddDays(3),
            FlightClasses = [new() { AvailableSeats = 1, TotalSeats = 1, Price = 15 }]
        });
        await db.SaveChangesAsync(ct);
        const string path = "/internal/inventory/holds";
        var id = Guid.NewGuid();
        var body = new CreateHold(id, 1, "economy", 1, 15, DateTime.UtcNow.AddMinutes(5));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path, body, ct)).StatusCode);
        client.DefaultRequestHeaders.Add("X-Inventory-Key", factory.ExportKey);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path, body, ct)).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Inventory-Key");
        client.DefaultRequestHeaders.Add("X-Inventory-Key", factory.ReservationKey);
        var accepted = await client.PostAsJsonAsync(path, body, ct);
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        var result = await accepted.Content.ReadFromJsonAsync<HoldResult>(ct);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(path, body, ct)).StatusCode);
        var lookup = await client.GetFromJsonAsync<HoldResult>($"{path}/by-reservation/{id}", ct);
        Assert.Equal(result!.HoldId, lookup!.HoldId);
        var target = $"{path}/{result.HoldId}";
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(target + "/confirm", new { reservationId = Guid.NewGuid() }, ct)).StatusCode);
        var command = new { reservationId = id };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(target + "/release", command, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(target + "/confirm", command, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(target + "/release", new { reservationId = id, reason = "abandonment" }, ct)).StatusCode);
    }
}
