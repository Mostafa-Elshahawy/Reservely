using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Reservely.Reservation.Domain.Entities;
using Reservely.Reservation.Infrastructure.Persistence;
using Reservely.Reservation.Infrastructure.Transactions;
using Reservely.Reservation.IntegrationTests.Infrastructure;

namespace Reservely.Reservation.IntegrationTests;

[Collection(nameof(ReservationFactory))]
public sealed class RecoveryTests(ReservationFactory factory) : IClassFixture<ReservationFactory>
{
    private sealed class Script(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(reply(request));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Current = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Current;
    }

    [Theory]
    [InlineData(0, "confirmed", "late", 0)]
    [InlineData(0, "confirmed", "wrong-price", 0)]
    [InlineData(0, "unknown", "", 0)]
    [InlineData(0, "confirmed", "unexpected-202", 0)]
    [InlineData(0, "confirmed", "error-code", 0)]
    [InlineData(0, "confirmed", "bad-identity", 0)]
    [InlineData(1, "confirmed", "unknown-hold", 0)]
    [InlineData(2, "released", "error-code", 0)]
    [InlineData(0, "confirmed", "", 201)]
    [InlineData(1, "confirmed", "corrupt", 201)]
    [InlineData(1, "confirmed", "conflict", 0)]
    [InlineData(1, "confirmed", "missing-hold", 0)]
    [InlineData(1, "expired", "", 409)]
    [InlineData(2, "confirmed", "", 0)]
    [InlineData(2, "released", "", 409)]
    [InlineData(4, "confirmed", "", 201)]
    [InlineData(5, "rejected", "", 409)]
    public Task Stage4Recovery(int phase, string state, string fault, int expected) =>
        AssertRecoveryAsync(phase, state, fault, expected);

    [Fact]
    public async Task RecoveryMeasuresTheCommittedOutcome()
    {
        var outcomes = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        listener.InstrumentPublished = (i, l) =>
        {
            if (i.Meter.Name == "Reservely.Reservation" && i.Name == "booking.recovery") l.EnableMeasurementEvents(i);
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            outcomes.Enqueue((string)Assert.Single(tags.ToArray()).Value!));
        listener.Start();
        await AssertRecoveryAsync(0, "confirmed", "", 201);
        Assert.Contains("confirmed", outcomes);
    }

    [Fact]
    public Task StaleLeaseCannotEmit() =>
        AssertRecoveryAsync((int)BookingPhase.PendingConfirm, "confirmed", "late", 0);

    private async Task AssertRecoveryAsync(int phase, string state, string fault, int expected)
    {
        await factory.ResetDatabaseAsync();
        var ct = TestContext.Current.CancellationToken;
        var clock = new Clock();
        var bookingId = Guid.NewGuid();
        var holdId = Guid.NewGuid();
        var key = Guid.NewGuid();
        const string snapshot = """
            {"Airline":"Air","FlightNumber":"A1","FlightStatusCode":"Scheduled","DepartureLounge":1,"ArrivalLounge":2,
            "DepartureTime":"2030-01-03T12:00:00Z","ArrivalTime":"2030-01-03T13:30:00Z","DepartureAirportName":"CAI",
            "ArrivalAirportName":"LHR","DepartureCity":"Cairo","DepartureCountry":"Egypt","ArrivalCity":"London","ArrivalCountry":"UK"}
            """;
        using (var seed = factory.Services.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<ReservationDbContext>();
            var op = new BookingOperation
            {
                UserId = "owner", Key = key, FlightId = 7, SeatCount = 1, ClassCode = "economy",
                ExpectedPrice = 12m, CreatedUtc = clock.Current.UtcDateTime.AddMinutes(-1),
                NextAttemptUtc = clock.Current.UtcDateTime, Attempts = 1
            };
            db.Operations.Add(op);
            var row = db.Entry(op);
            row.Property(o => o.BookingId).CurrentValue = bookingId;
            row.Property(o => o.Phase).CurrentValue = (BookingPhase)phase;
            if (phase != 0)
            {
                row.Property(o => o.HoldId).CurrentValue = holdId;
                row.Property(o => o.Snapshot).CurrentValue = fault == "corrupt" ? "{" : snapshot;
            }
            if (phase >= 4) row.Property(o => o.Status).CurrentValue = expected;
            await db.SaveChangesAsync(ct);
        }

        var calls = 0;
        using var http = new HttpClient(new Script(request =>
        {
            calls++;
            if (fault == "late") clock.Current = clock.Current.AddSeconds(46);
            if (fault == "missing-hold" && request.Method == HttpMethod.Get)
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            return new HttpResponseMessage(fault == "unexpected-202" ? HttpStatusCode.Accepted : HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    state, reservationId = fault == "bad-identity" ? Guid.NewGuid() : bookingId,
                    holdId = fault == "unknown-hold" ? Guid.NewGuid() : holdId,
                    code = fault == "error-code" ? "unrecognized" : null, unitPrice = fault == "wrong-price" ? 13m : 12m,
                    snapshot = JsonSerializer.Deserialize<JsonElement>(fault == "conflict" ? snapshot.Replace("A1", "B2") : snapshot)
                })
            };
        })) { BaseAddress = new Uri("https://inventory.test") };
        using var scope = factory.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
        var workflow = new BookingWorkflow(store, new InventoryClient(http), clock, NullLogger<BookingWorkflow>.Instance);
        await workflow.RecoverAsync(ct);
        var saved = await store.Operations.AsNoTracking().SingleAsync(ct);
        Assert.Equal(expected, saved.Status);
        Assert.Equal(expected == 201 && phase < 4 ? 1 : 0, await store.Reservations.CountAsync(ct));
        Assert.Equal(expected == 201 && phase < 4 ? 1 : 0, await store.OutboxMessages.CountAsync(ct));
        if (phase >= 4) Assert.Equal(0, calls);
        if (fault == "missing-hold") Assert.Equal(1, calls);
        if (fault == "late") Assert.Equal((BookingPhase)phase, saved.Phase);
    }
}
