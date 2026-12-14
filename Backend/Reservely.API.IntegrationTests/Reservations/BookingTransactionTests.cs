using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Reservely.API.IntegrationTests.Infrastructure;
using Reservely.Gateway.IntegrationTests.Infrastructure;
using Reservely.Reservation.Infrastructure.Persistence;
using Xunit;

namespace Reservely.API.IntegrationTests.Reservations;

[Collection(nameof(ReservelyApiFactory))]
public sealed class BookingTransactionTests(ReservelyApiFactory factory) : IClassFixture<ReservelyApiFactory>, IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [InlineData("before-send")]
    [InlineData("/holds")]
    [InlineData("/confirm")]
    [InlineData("/release")]
    public async Task LostResponseResumesExactlyOnce(string lost)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = factory.CreateClient();
        var user = Guid.NewGuid().ToString();
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User", subject: user);
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        var path = $"/api/user/{user}/userreservation";
        var body = new { numberOfSeats = 2, flightId, flightClassType = 0, expectedPrice = 125.50m };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path + "/create", body, ct)).StatusCode);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        factory.LoseResponse = lost;
        using var first = await client.PostAsJsonAsync(path + "/create", body, ct);
        Assert.Equal(lost == "/release" ? HttpStatusCode.Created : HttpStatusCode.Accepted, first.StatusCode);
        if (first.StatusCode == HttpStatusCode.Accepted)
            Assert.Equal(TimeSpan.FromSeconds(2), first.Headers.RetryAfter?.Delta);
        await ResumeAsync(ct);
        using var retry = await client.PostAsJsonAsync(path + "/create", body, ct);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        var replay = await client.PostAsJsonAsync(path + "/create", body, ct);
        Assert.Equal(retry.Headers.Location, replay.Headers.Location);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(path + "/create", body with { numberOfSeats = 1 }, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(path + "/create", body with { expectedPrice = 126m }, ct)).StatusCode);
        Assert.Equal(18, await factory.AvailableAsync());
        var id = await factory.GetReservationIdForUserAsync(user);
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var cancel = path + "/cancel/" + id;
        var response = await client.PatchAsync(cancel, null, ct);
        Assert.Equal(lost == "/release" ? HttpStatusCode.Accepted : HttpStatusCode.NoContent, response.StatusCode);
        await ResumeAsync(ct);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PatchAsync(cancel, null, ct)).StatusCode);
        Assert.Equal(2, await factory.GetReservationStatusValueAsync(id));
        Assert.Equal(20, await factory.AvailableAsync());
    }

    [Fact]
    public async Task SameKeyIsIsolatedByUserAndCancellationCutoffIsEnforced()
    {
        var ct = TestContext.Current.CancellationToken;
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddHours(24));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        foreach (var user in new[] { "first", "second" })
        {
            client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User", subject: user);
            using var response = await client.PostAsJsonAsync($"/api/user/{user}/userreservation/create",
                new { numberOfSeats = 1, flightId, flightClassType = 0, expectedPrice = 125.50m }, ct);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
        var id = await factory.GetReservationIdForUserAsync("second");
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var cancel = await client.PatchAsync($"/api/user/second/userreservation/cancel/{id}", null, ct);
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
        Assert.Equal(18, await factory.AvailableAsync());
    }

    [Fact]
    public async Task ConfirmedInventorySurvivesLocalInsertFailure()
    {
        var ct = TestContext.Current.CancellationToken;
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailInsert BEFORE INSERT ON Reservations BEGIN SELECT RAISE(ABORT, 'injected'); END", ct);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User", subject: "owner");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        using var result = await client.PostAsJsonAsync("/api/user/owner/userreservation/create",
            new { flightId, flightClassType = 0, numberOfSeats = 2, expectedPrice = 125.50m }, ct);
        Assert.Equal(HttpStatusCode.Accepted, result.StatusCode);
        Assert.False(await db.Reservations.AnyAsync(ct));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailInsert", ct);
        await ResumeAsync(ct);
        Assert.Equal(18, await factory.AvailableAsync());
        Assert.Equal(1, await db.Reservations.CountAsync(ct));
    }

    [Fact]
    public async Task ReplacementWorkerReclaimsAbandonedLease()
    {
        var ct = TestContext.Current.CancellationToken;
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
            db.Operations.Add(new Reservely.Reservation.Domain.Entities.BookingOperation
            {
                UserId = "owner", Key = Guid.NewGuid(), FlightId = flightId, SeatCount = 2,
                ClassCode = "economy", ExpectedPrice = 125.50m, Attempts = 1,
                CreatedUtc = DateTime.UtcNow.AddMinutes(-1), NextAttemptUtc = DateTime.UtcNow.AddSeconds(-1),
                Version = Guid.NewGuid()
            });
            await db.SaveChangesAsync(ct);
        }
        await ResumeAsync(ct);
        Assert.True(await factory.GetReservationIdForUserAsync("owner") > 0);
        Assert.Equal(18, await factory.AvailableAsync());
    }

    private async Task ResumeAsync(CancellationToken ct)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
        await db.Operations.ExecuteUpdateAsync(s => s.SetProperty(o => o.NextAttemptUtc, DateTime.UtcNow.AddMinutes(-1)), ct);
        await scope.ServiceProvider.GetRequiredService<Reservely.Reservation.Infrastructure.Transactions.BookingWorkflow>().RecoverAsync(ct);
    }
}
