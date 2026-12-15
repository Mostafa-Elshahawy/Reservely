using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Reservely.Contracts;
using Reservely.Inventory.Infrastructure.Persistence;

namespace Reservely.Messaging.IntegrationTests;

[Collection("MessagingSql")]
public sealed class SqlInboxRaceTests
{
    public static bool Enabled => Environment.GetEnvironmentVariable("MESSAGING_CI") == "1";
    private readonly CancellationToken ct = TestContext.Current.CancellationToken;

    private static InventoryDbContext Open()
    {
        var connection = Environment.GetEnvironmentVariable("INVENTORY_TEST_SQL");
        if (connection?.StartsWith("Server=127.0.0.1,1433;Database=ReservelyDB;", StringComparison.Ordinal) != true)
            throw new InvalidOperationException("Requires the disposable CI database.");
        return new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
            .UseSqlServer(connection, s => s.MigrationsHistoryTable(InventoryPersistence.MigrationsHistoryTable,
                InventoryPersistence.Schema)).Options);
    }

    [Fact(Skip = "Disposable messaging CI database only", SkipUnless = nameof(Enabled))]
    public async Task SqlLeaseTakeover()
    {
        await using var first = Open();
        await using var second = Open();
        await first.Database.MigrateAsync(ct);
        var row = OutboxMessage.Create(nameof(FlightUpdatedV1), 7, 2, "test", Guid.NewGuid(),
            new FlightTombstoneV1(7, 2));
        first.OutboxMessages.Add(row);
        await first.SaveChangesAsync(ct);
        await first.OutboxMessages.Where(x => x.MessageId == row.MessageId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.NextAttemptUtc, DateTime.UtcNow.AddMinutes(-1)), ct);
        var a = new OutboxStore<InventoryDbContext>(first, TimeProvider.System);
        var b = new OutboxStore<InventoryDbContext>(second, TimeProvider.System);
        var attempts = await Task.WhenAll(a.TryClaimAsync(row.MessageId, ct), b.TryClaimAsync(row.MessageId, ct));
        var stale = Assert.Single(attempts.OfType<Claim>());
        await first.OutboxMessages.Where(x => x.MessageId == row.MessageId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LeaseUntilUtc, DateTime.UtcNow.AddMinutes(-1)), ct);
        var winner = await b.TryClaimAsync(row.MessageId, ct);
        Assert.NotNull(winner);
        Assert.Equal(stale.Payload, winner.Payload);
        Assert.False(await a.FinishAsync(stale, PublishOutcome.Confirmed, ct));
        Assert.True(await b.FinishAsync(winner, PublishOutcome.Confirmed, ct));
        Assert.False(await a.FinishAsync(stale, PublishOutcome.Unknown, ct));
    }

    private sealed class Effect : IEventHandler<InventoryDbContext>
    {
        public async Task HandleAsync(InventoryDbContext db, EventEnvelope<JsonElement> message, CancellationToken ct)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO [inventory].[TestEffects] ([MessageId]) VALUES ({message.MessageId})", ct);
        }
    }

    [Fact(Skip = "Disposable messaging CI database only", SkipUnless = nameof(Enabled))]
    public async Task DuplicateInboxRace()
    {
        await using var db = Open();
        await db.Database.MigrateAsync(ct);
        await db.Database.ExecuteSqlRawAsync(
            "CREATE TABLE [inventory].[TestEffects] ([MessageId] uniqueidentifier NOT NULL)", ct);
        var row = DispatcherTests.Sample();
        var message = EventCodec.Decode(row.Payload);
        async Task<InboxResult> Consume()
        {
            await using var replica = Open();
            var inbox = new InboxTransaction<InventoryDbContext>(replica, new Effect(), TimeProvider.System);
            return await inbox.ApplyOnceAsync("test", message, SHA256.HashData(row.Payload), ct);
        }
        var results = await Task.WhenAll(Consume(), Consume());
        Assert.Contains(InboxResult.Applied, results);
        Assert.Contains(InboxResult.Duplicate, results);
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS [Value] FROM [inventory].[TestEffects]").SingleAsync(ct));
    }
}
