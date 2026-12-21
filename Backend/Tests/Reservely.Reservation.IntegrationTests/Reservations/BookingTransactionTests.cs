using Microsoft.AspNetCore.Mvc.Testing;
using System.Net;
using System.Net.Http.Json;
using System.Diagnostics;
using Reservely.Contracts;
using Reservely.Inventory.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Reservely.Reservation.IntegrationTests.Infrastructure;
using Reservely.Gateway.IntegrationTests.Infrastructure;
using Reservely.Reservation.Infrastructure.Persistence;
using Xunit;

namespace Reservely.Reservation.IntegrationTests.Reservations;

[Collection(nameof(ReservationFactory))]
public sealed class BookingTransactionTests(ReservationFactory factory) : IClassFixture<ReservationFactory>, IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task BookingCarriesTheIncomingTraceAcrossInventoryHttpAndBothOutboxes()
    {
        var ct = TestContext.Current.CancellationToken;
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var trace = ActivityTraceId.CreateRandom();
        var parent = ActivitySpanId.CreateRandom();
        client.DefaultRequestHeaders.Add("traceparent", $"00-{trace}-{parent}-01");
        using var response = await client.PostAsJsonAsync("/api/reservations",
            new { numberOfSeats = 1, flightId, flightClassType = 0, expectedPrice = 125.50m }, ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        await using var reservations = factory.Services.CreateAsyncScope();
        await using var inventory = factory.InventoryServices.CreateAsyncScope();
        var confirmation = await reservations.ServiceProvider.GetRequiredService<ReservationDbContext>()
            .OutboxMessages.SingleAsync(m => m.EventType == nameof(ReservationConfirmedV1), ct);
        var seats = await inventory.ServiceProvider.GetRequiredService<InventoryDbContext>()
            .OutboxMessages.SingleAsync(m => m.EventType == nameof(InventoryChangedV1), ct);
        Assert.NotEqual(Span(confirmation.Payload), Span(seats.Payload));

        ActivitySpanId Span(byte[] payload)
        {
            Assert.True(ActivityContext.TryParse(EventCodec.Decode(payload).TraceParent, null, out var context));
            Assert.Equal(trace, context.TraceId);
            Assert.NotEqual(parent, context.SpanId);
            return context.SpanId;
        }
    }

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
        var path = $"/api/reservations";
        var body = new { numberOfSeats = 2, flightId, flightClassType = 0, expectedPrice = 125.50m };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, body, ct)).StatusCode);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        factory.LoseResponse = lost;
        using var first = await client.PostAsJsonAsync(path, body, ct);
        Assert.Equal(lost == "/release" ? HttpStatusCode.Created : HttpStatusCode.Accepted, first.StatusCode);
        if (first.StatusCode == HttpStatusCode.Accepted)
        {
            Assert.Equal(TimeSpan.FromSeconds(2), first.Headers.RetryAfter?.Delta);
            Assert.Empty(await EventTypesAsync(ct));
        }
        await ResumeAsync(ct);
        using var retry = await client.PostAsJsonAsync(path, body, ct);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        var replay = await client.PostAsJsonAsync(path, body, ct);
        Assert.Equal(retry.Headers.Location, replay.Headers.Location);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(path, body with { numberOfSeats = 1 }, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(path, body with { expectedPrice = 126m }, ct)).StatusCode);
        Assert.Equal(18, await factory.AvailableAsync());
        var id = await factory.GetReservationIdForUserAsync(user);
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        Assert.Equal($"/api/reservations/{id}", replay.Headers.Location?.OriginalString);
        var cancel = path + "/" + id + "/cancel";
        var response = await client.PatchAsync(cancel, null, ct);
        Assert.Equal(lost == "/release" ? HttpStatusCode.Accepted : HttpStatusCode.NoContent, response.StatusCode);
        await ResumeAsync(ct);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PatchAsync(cancel, null, ct)).StatusCode);
        Assert.Equal(2, await factory.GetReservationStatusValueAsync(id));
        Assert.Equal(2, await factory.AvailabilityEventCountAsync(ct));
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
            using var response = await client.PostAsJsonAsync($"/api/reservations",
                new { numberOfSeats = 1, flightId, flightClassType = 0, expectedPrice = 125.50m }, ct);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
        var id = await factory.GetReservationIdForUserAsync("second");
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var cancel = await client.PatchAsync($"/api/reservations/{id}/cancel", null, ct);
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
        Assert.Equal(["ReservationConfirmedV1", "ReservationConfirmedV1"], await EventTypesAsync(ct));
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
        using var result = await client.PostAsJsonAsync("/api/reservations",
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

    [Fact]
    public async Task StaleEditCannotOverwriteHeldCapacity()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = factory.NewInventoryClient();
        var departure = DateTime.UtcNow.AddDays(3);
        var id = await factory.SeedFlightAsync(departure);
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User", subject: "owner");
        using var backend = factory.CreateClient();
        backend.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
        backend.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var booking = await backend.PostAsJsonAsync("/api/reservations",
            new { flightId = id, numberOfSeats = 2, flightClassType = 0, expectedPrice = 125.50m }, ct);
        Assert.Equal(HttpStatusCode.Created, booking.StatusCode);
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("Admin", write: true);
        Task<HttpResponseMessage> Edit(int totalSeats) => client.PatchAsJsonAsync($"/api/flight/update/{id}",
            new { departureTime = departure, arrivalTime = departure.AddHours(2), departureLounge = 3, arrivalLounge = 7,
                status = 0, flightClasses = new[] { new { classType = 0, totalSeats, availableSeats = 20, price = 125m } } }, ct);
        Assert.Equal(HttpStatusCode.Conflict, (await Edit(1)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Edit(21)).StatusCode);
        Assert.Equal(19, await factory.AvailableAsync());
    }

    [Theory]
    [InlineData(21, 125.50, "sold_out")]
    [InlineData(1, 120, "price_changed")]
    public async Task RejectedBookingReplaysWithoutAllocating(int count, double price, string code)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = factory.CreateClient();
        var id = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        var body = new { flightId = id, numberOfSeats = count, flightClassType = 0, expectedPrice = price };
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User", subject: "owner");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        for (var i = 0; i < 2; i++)
        {
            using var response = await client.PostAsJsonAsync("/api/reservations", body, ct);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(code, (await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct))
                .GetProperty("code").GetString());
        }
        Assert.Equal(20, await factory.AvailableAsync());
        Assert.Equal("[]", await client.GetStringAsync("/api/reservations", ct));
        Assert.Empty(await EventTypesAsync(ct));
    }

    [Fact]
    public async Task JournalFailureBeforeDispatchReturnsUnavailable()
    {
        var ct = TestContext.Current.CancellationToken;
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER StopWrites BEFORE INSERT ON BookingOperations BEGIN SELECT RAISE(ABORT, 'injected'); END", ct);
        using var client = factory.CreateClient();
        var id = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User", subject: "owner");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var response = await client.PostAsJsonAsync("/api/reservations",
            new { flightId = id, numberOfSeats = 1, flightClassType = 0, expectedPrice = 125.50m }, ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(20, await factory.AvailableAsync());
        Assert.False(await db.Operations.AnyAsync(ct));
    }

    [Fact]
    public async Task ReplacementHostFinishesAcceptedCancellationPastCutoff()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User", subject: "owner");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var flightId = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        using var create = await client.PostAsJsonAsync("/api/reservations",
            new { flightId, numberOfSeats = 2, flightClassType = 0, expectedPrice = 125.50m }, ct);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var path = create.Headers.Location!.OriginalString + "/cancel";
        var key = Guid.NewGuid();
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", key.ToString());
        factory.LoseResponse = "before-send";
        Assert.Equal(HttpStatusCode.Accepted, (await client.PatchAsync(path, null, ct)).StatusCode);
        Assert.Equal(18, await factory.AvailableAsync());
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
            await db.Reservations.ExecuteUpdateAsync(s => s.SetProperty(r => r.DepartureTime, DateTime.UtcNow.AddHours(1)), ct);
            await db.Operations.Where(o => o.Key == key).ExecuteUpdateAsync(s =>
                s.SetProperty(o => o.NextAttemptUtc, DateTime.UtcNow.AddMinutes(-1)), ct);
        }
        await using var replacement = factory.WithWebHostBuilder(_ => { });
        using var retry = replacement.CreateClient();
        retry.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
        retry.DefaultRequestHeaders.Add("Idempotency-Key", key.ToString());
        Assert.Equal(HttpStatusCode.NoContent, (await retry.PatchAsync(path, null, ct)).StatusCode);
        Assert.Equal(20, await factory.AvailableAsync());
    }

    private async Task<string[]> EventTypesAsync(CancellationToken ct)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
        return await db.OutboxMessages.Select(m => m.EventType).ToArrayAsync(ct);
    }

    private async Task ResumeAsync(CancellationToken ct)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
        await db.Operations.ExecuteUpdateAsync(s => s.SetProperty(o => o.NextAttemptUtc, DateTime.UtcNow.AddMinutes(-1)), ct);
        await scope.ServiceProvider.GetRequiredService<Reservely.Reservation.Infrastructure.Transactions.BookingWorkflow>().RecoverAsync(ct);
    }
}
