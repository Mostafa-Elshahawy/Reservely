using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Reservely.Reservation.Infrastructure.Persistence;
using Reservely.Reservation.Infrastructure.Transactions;

namespace Reservely.Reservation.IntegrationTests;

public sealed class SqlConcurrencyTests
{
    private static readonly string? Connection = Environment.GetEnvironmentVariable("RESERVATION_TEST_SQL");
    public static bool Enabled => !string.IsNullOrWhiteSpace(Connection);
    private readonly string user = Guid.NewGuid().ToString();
    private readonly Guid key = Guid.NewGuid();
    private readonly BookingRequest request = new(7, 1, 0, 125.50m);
    private readonly CancellationToken ct = TestContext.Current.CancellationToken;

    private static ReservationDbContext Open() => new(new DbContextOptionsBuilder<ReservationDbContext>()
        .UseSqlServer(Connection, sql => sql.MigrationsHistoryTable(ReservationPersistence.MigrationsHistoryTable,
            ReservationPersistence.Schema)).Options);

    private sealed class Inventory : HttpMessageHandler
    {
        public readonly ConcurrentDictionary<Guid, Guid> Holds = new();
        public readonly TaskCompletionSource Confirmed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Pause;
        public int Releases;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken ct)
        {
            var url = message.RequestUri!.AbsolutePath;
            var lookup = message.Method == HttpMethod.Get;
            var id = lookup ? Guid.Parse(url.Split('/').Last()) :
                (await message.Content!.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct)).GetProperty("reservationId").GetGuid();
            var create = url.EndsWith("/holds", StringComparison.Ordinal);
            var release = url.EndsWith("/release", StringComparison.Ordinal);
            if (create) Holds.TryAdd(id, Guid.NewGuid());
            if (release) Interlocked.Increment(ref Releases);
            if (Pause && !lookup && !create && !release)
            {
                Confirmed.TrySetResult();
                await Resume.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    reservationId = id, holdId = Holds[id], unitPrice = 125.50m,
                    state = create ? "active" : release ? "released" : "confirmed",
                    snapshot = new
                    {
                        airline = "Air", flightNumber = "A1", flightStatusCode = "Scheduled",
                        departureLounge = 1, arrivalLounge = 2, departureTime = "2099-01-01T01:00:00Z",
                        arrivalTime = "2099-01-01T02:00:00Z", departureAirportName = "CAI",
                        arrivalAirportName = "LHR", departureCity = "Cairo", departureCountry = "Egypt",
                        arrivalCity = "London", arrivalCountry = "UK"
                    }
                })
            };
        }
    }

    private async Task<BookingResult> RunAsync(Inventory inventory, Guid operationKey, int? cancel = null,
        BookingRequest? body = null)
    {
        await using var db = Open();
        using var client = new HttpClient(inventory, false) { BaseAddress = new Uri("https://inventory.test") };
        var workflow = new BookingWorkflow(db, new InventoryClient(client), TimeProvider.System, NullLogger<BookingWorkflow>.Instance);
        return await workflow.SubmitAsync(user, operationKey, cancel == null ? body ?? request : null, cancel, ct);
    }

    [Fact(Skip = "Disposable SQL Server runs in CI", SkipUnless = nameof(Enabled))]
    public async Task SameKeyHasOneWinner()
    {
        await using var db = Open();
        await db.Database.MigrateAsync(ct);
        using var inventory = new Inventory();
        var results = await Task.WhenAll(RunAsync(inventory, key), RunAsync(inventory, key));
        Assert.All(results, r => Assert.True(r.Status is 201 or 202));
        var replay = await RunAsync(inventory, key);
        Assert.Equal(201, replay.Status);
        Assert.Equal(409, (await RunAsync(inventory, key, body: request with { ExpectedPrice = 1m })).Status);
        Assert.Single(inventory.Holds);
        Assert.Equal(replay.Id, (await db.Reservations.SingleAsync(r => r.UserId == user, ct)).Id);
        Assert.Equal(1, await db.Operations.CountAsync(o => o.UserId == user, ct));
        Assert.Equal(["ReservationConfirmedV1"], await EventTypesAsync(db, replay.Id!.Value));
    }

    [Fact(Skip = "Disposable SQL Server runs in CI", SkipUnless = nameof(Enabled))]
    public async Task LateWorkerCannotCommitAfterTakeover()
    {
        await using var db = Open();
        await db.Database.MigrateAsync(ct);
        using var inventory = new Inventory { Pause = true };
        var first = RunAsync(inventory, key);
        try
        {
            await inventory.Confirmed.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
            await db.Operations.Where(o => o.UserId == user)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.NextAttemptUtc, DateTime.UtcNow.AddMinutes(-1)), ct);
            Assert.Equal(201, (await RunAsync(inventory, key)).Status);
        }
        finally { inventory.Resume.TrySetResult(); }
        var late = await first;
        Assert.Equal(201, late.Status);
        Assert.Equal(late.Id, (await db.Reservations.SingleAsync(r => r.UserId == user, ct)).Id);
        Assert.Equal(["ReservationConfirmedV1"], await EventTypesAsync(db, late.Id!.Value));
        Assert.Single(inventory.Holds);
    }

    [Fact(Skip = "Disposable SQL Server runs in CI", SkipUnless = nameof(Enabled))]
    public async Task CompetingCancelKeysReleaseOnce()
    {
        await using var db = Open();
        await db.Database.MigrateAsync(ct);
        using var inventory = new Inventory();
        var booking = await RunAsync(inventory, key);
        Assert.Equal(201, booking.Status);
        var keys = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var results = await Task.WhenAll(keys.Select(k => RunAsync(inventory, k, booking.Id)));
        Assert.Equal([204, 409], results.Select(r => r.Status).Order());
        var winner = keys[Array.FindIndex(results, r => r.Status == 204)];
        Assert.Equal(204, (await RunAsync(inventory, winner, booking.Id)).Status);
        Assert.Equal(1, inventory.Releases);
        Assert.Equal(["ReservationConfirmedV1", "ReservationCancelledV1"], await EventTypesAsync(db, booking.Id!.Value));
    }

    private Task<string[]> EventTypesAsync(ReservationDbContext db, int id) =>
        db.OutboxMessages.Where(m => m.AggregateId == id).OrderBy(m => m.AggregateRevision)
            .Select(m => m.EventType).ToArrayAsync(ct);
}
