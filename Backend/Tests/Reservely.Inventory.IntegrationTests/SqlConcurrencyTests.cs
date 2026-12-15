using System.Net;
using Reservely.Gateway.IntegrationTests.Infrastructure;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Reservely.Contracts;
using Reservely.Inventory.Domain.Entities;
using Reservely.Inventory.Infrastructure.Holds;
using Reservely.Inventory.Infrastructure.Persistence;
using Xunit;

namespace Reservely.Inventory.IntegrationTests;

public sealed class SqlConcurrencyTests
{
    // Keep secrets and request data out of CI reports while identifying server-side failures.
    private sealed class FailureDiagnostics : IExceptionHandler
    {
        public ValueTask<bool> TryHandleAsync(HttpContext context, Exception error, CancellationToken ct)
        {
            var cause = error.GetBaseException();
            context.Response.Headers["X-Test-Failure"] = cause is SqlException sql
                ? $"SqlException {sql.Number}"
                : $"{cause.GetType().Name} at {cause.TargetSite?.DeclaringType?.Name}.{cause.TargetSite?.Name}";
            return ValueTask.FromResult(false);
        }
    }

    public static bool Enabled => Environment.GetEnvironmentVariable("INVENTORY_TEST_SQL") != null;

    [Fact]
    public void MigrationRefusesUnmatchedBalances()
    {
        using var db = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
            .UseSqlServer("Server=unused;Database=ScriptOnly;Integrated Security=true").Options);
        var sql = db.GetService<IMigrator>().GenerateScript();
        Assert.Contains("THROW 51001", sql);
    }

    [Fact(Skip = "Disposable SQL Server runs in CI", SkipUnless = nameof(Enabled))]
    public async Task TwoReplicasNeverOversell()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var issuer = await StubUpstream.StartAsync(ct);
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        WebApplicationFactory<Api.Program> Replica() => new WebApplicationFactory<Api.Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Inventory", Environment.GetEnvironmentVariable("INVENTORY_TEST_SQL"));
            builder.UseSetting("Internal:ReservationKey", key);
            builder.UseSetting("Internal:ExportKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
            builder.UseSetting("Jwt:AuthBaseAddress", issuer.BaseAddress.ToString());
            builder.UseSetting("Jwt:Issuer", "https://issuer.test");
            builder.UseSetting("Jwt:Audience", "test");
            builder.UseSetting("Logging:LogLevel:Default", "Warning");
            builder.ConfigureServices(services => services.AddExceptionHandler<FailureDiagnostics>());
        });
        await using var first = Replica();
        await using var second = Replica();
        using var a = first.CreateClient();
        using var b = second.CreateClient();
        foreach (var client in new[] { a, b })
        {
            client.DefaultRequestHeaders.Add("X-Inventory-Key", key);
            client.Timeout = TimeSpan.FromMinutes(2);
        }
        using var admin = first.CreateClient();
        admin.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("Admin", write: true);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/health/ready", ct)).StatusCode);
        await using var scope = first.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var airports = await db.Airports.OrderBy(x => x.Id).Take(2).ToListAsync(ct);
        const string path = "/internal/inventory/holds";
        for (int round = 0; round < 2; round++)
        {
            var flight = new Flight
            {
                DepartureLounge = 1, ArrivalLounge = 2,
                Airline = "CI", FlightNumber = Guid.NewGuid().ToString("N"),
                DepartureAirportId = airports[0].Id, ArrivalAirportId = airports[1].Id,
                DepartureTime = DateTime.UtcNow.AddDays(2), ArrivalTime = DateTime.UtcNow.AddDays(3),
                FlightClasses = [new() { TotalSeats = 100, AvailableSeats = 100, Price = 100 }]
            };
            db.Add(flight);
            await db.SaveChangesAsync(ct);
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<HoldReplyForTest> Attempt(int i)
            {
                await start.Task;
                var client = i % 2 == 0 ? a : b;
                var command = new CreateHold(Guid.NewGuid(), flight.Id, "economy", 1, 100, DateTime.UtcNow.AddMinutes(5));
                using var response = await client.PostAsJsonAsync(path, command, ct);
                if (response.Headers.TryGetValues("X-Test-Failure", out var failure))
                    Assert.Fail($"Hold creation failed with {response.StatusCode}: {failure.Single()}");
                var result = await response.Content.ReadFromJsonAsync<HoldResult>(ct);
                if (response.StatusCode == HttpStatusCode.Conflict)
                {
                    Assert.Equal("sold_out", result!.Code);
                    return new(command, null);
                }
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var confirm = await client.PostAsJsonAsync($"{path}/{result!.HoldId}/confirm",
                    new { command.ReservationId }, ct);
                Assert.Equal("confirmed", (await confirm.Content.ReadFromJsonAsync<HoldResult>(ct))!.State);
                return new(command, result.HoldId);
            }
            var attempts = Enumerable.Range(0, 1000).Select(Attempt).ToArray();
            start.SetResult();
            var outcomes = await Task.WhenAll(attempts);
            Assert.Equal(900, outcomes.Count(x => x.Id == null));
            var winners = outcomes.Where(x => x.Id != null).ToArray();
            Assert.Equal(100, winners.Length);
            var seats = db.FlightClasses.AsNoTracking().Where(c => c.FlightId == flight.Id);
            Assert.Equal(0, (await seats.SingleAsync(ct)).AvailableSeats);
            var winner = winners[0];
            using var replay = await a.PostAsJsonAsync(path, winner.Request, ct);
            Assert.Equal(winner.Id, (await replay.Content.ReadFromJsonAsync<HoldResult>(ct))!.HoldId);
            using var conflict = await b.PostAsJsonAsync(path, winner.Request with { SeatCount = 2 }, ct);
            Assert.Equal("key_conflict", (await conflict.Content.ReadFromJsonAsync<HoldResult>(ct))!.Code);
            var cancel = new { winner.Request.ReservationId, reason = "cancellation" };
            foreach (var response in await Task.WhenAll(new[] { a, b }.Select(client =>
                         client.PostAsJsonAsync($"{path}/{winner.Id}/release", cancel, ct))))
                response.EnsureSuccessStatusCode().Dispose();
            Assert.Equal(1, (await seats.SingleAsync(ct)).AvailableSeats);
            Assert.Equal(99, await db.SeatHolds.CountAsync(h => h.FlightId == flight.Id && h.State == HoldState.Confirmed, ct));

            var duplicate = winner.Request with { ReservationId = Guid.NewGuid(), AcceptBeforeUtc = DateTime.UtcNow.AddMinutes(5) };
            var competing = await Task.WhenAll(a.PostAsJsonAsync(path, duplicate, ct), b.PostAsJsonAsync(path, duplicate, ct));
            Assert.Single(competing, r => r.StatusCode == HttpStatusCode.Created);
            Assert.Single(competing, r => r.StatusCode == HttpStatusCode.OK);
            foreach (var response in competing) response.Dispose();
            var due = await db.SeatHolds.AsNoTracking().SingleAsync(h => h.ReservationId == duplicate.ReservationId, ct);
            await db.SeatHolds.Where(h => h.ReservationId == duplicate.ReservationId)
                .ExecuteUpdateAsync(s => s.SetProperty(h => h.ExpiresAtUtc, DateTime.UtcNow.AddHours(-1)), ct);
            await using var other = second.Services.CreateAsyncScope();
            var expire = other.ServiceProvider.GetRequiredService<HoldStore>().ExpireAsync(ct);
            var confirmLate = a.PostAsJsonAsync($"{path}/{due.HoldId}/confirm", new { due.ReservationId }, ct);
            var abandon = b.PostAsJsonAsync($"{path}/{due.HoldId}/release", new { due.ReservationId, reason = "abandonment" }, ct);
            await Task.WhenAll(expire, confirmLate, abandon);
            using var lateResponse = await confirmLate;
            using var releaseResponse = await abandon;
            Assert.Equal(HttpStatusCode.Conflict, lateResponse.StatusCode);
            Assert.Equal("expired", (await releaseResponse.Content.ReadFromJsonAsync<HoldResult>(ct))!.State);
            Assert.Equal(1, (await seats.SingleAsync(ct)).AvailableSeats);

            var multi = duplicate with { ReservationId = Guid.NewGuid(), SeatCount = 2 };
            var edit = admin.PatchAsJsonAsync($"/api/flight/update/{flight.Id}", new
            {
                flightClasses = new[] { new { classType = 0, totalSeats = 102, availableSeats = 100, price = 100 } }
            }, ct);
            var submissions = await Task.WhenAll(a.PostAsJsonAsync(path, multi, ct),
                b.PostAsJsonAsync(path, multi with { SeatCount = 3 }, ct));
            using var edited = await edit;
            Assert.Equal(HttpStatusCode.NoContent, edited.StatusCode);
            var decisions = new List<HoldResult>();
            foreach (var response in submissions)
            {
                decisions.Add((await response.Content.ReadFromJsonAsync<HoldResult>(ct))!);
                response.Dispose();
            }
            Assert.Single(decisions, d => d.Code == "key_conflict");
            Assert.Single(decisions, d => d.Code == "sold_out" || d.State == "active");
            var allocated = await db.SeatHolds.Where(h => h.FlightId == flight.Id &&
                (h.State == HoldState.Active || h.State == HoldState.Confirmed)).SumAsync(h => h.SeatCount, ct);
            Assert.Equal(102, allocated + (await seats.SingleAsync(ct)).AvailableSeats);

            // 100 allocations, one cancellation, one replacement and its expiry, then
            // the capacity edit and possibly one successful multi-seat allocation.
            int finalRevision = decisions.Any(d => d.State == "active") ? 105 : 104;
            var events = await db.OutboxMessages.AsNoTracking().Where(m => m.AggregateId == flight.Id)
                .OrderBy(m => m.AggregateRevision).ToArrayAsync(ct);
            var counts = events.Where(m => m.EventType == "InventoryChangedV1").ToArray();
            Assert.Equal(Enumerable.Range(1, finalRevision).Select(n => (long)n), counts.Select(m => m.AggregateRevision));
            var editEvent = Assert.Single(events, m => m.EventType == "FlightUpdatedV1");
            Assert.Equal(104L, editEvent.AggregateRevision);
            Assert.Equal(finalRevision, await db.Flights.Where(f => f.Id == flight.Id).Select(f => f.Revision).SingleAsync(ct));
            var available = counts.Select(m => EventCodec.Decode(m.Payload).Data.GetProperty("flightClasses")[0]
                .GetProperty("availableSeats").GetInt32()).ToArray();
            Assert.Equal(Enumerable.Range(0, 100).Reverse(), available.Take(100));
            Assert.Equal([1, 0, 1, 3], available[100..104]);
            Assert.Equal(102 - allocated, available[^1]);
        }
    }

    private sealed record HoldReplyForTest(CreateHold Request, Guid? Id);
}
