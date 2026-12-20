using Microsoft.EntityFrameworkCore;
using Reservely.Messaging.RabbitMq;
using Reservely.Notification.IntegrationTests.Infrastructure;
using Reservely.Notification.Worker.Consumption;

namespace Reservely.Notification.IntegrationTests;

public sealed class SubscriptionTests : IDisposable
{
    private readonly NotificationDatabase database = new();
    private readonly ManualClock clock = new();
    private readonly Transport transport = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Transport : ISerialSubscription
    {
        public readonly List<(string Queue, ushort Prefetch)> Calls = [];
        public Func<Action, Action, CancellationToken, Task> Run = (_, _, _) => throw new IOException();

        public Task SubscribeAsync(string queue, ushort prefetch, Action acknowledged, Action rejected, CancellationToken ct)
        {
            Calls.Add((queue, prefetch));
            return Run(acknowledged, rejected, ct);
        }
    }

    private async Task WaitForDelay(int seconds)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        while (clock.NextDueUtc is null)
        {
            deadline.Token.ThrowIfCancellationRequested();
            await Task.Yield();
        }
        Assert.Equal(clock.GetUtcNow().AddSeconds(seconds), clock.NextDueUtc);
    }

    [Fact]
    public async Task ReadOnlyDatabaseBlocksResubscriptionUntilWritesRecover()
    {
        await using var db = database.CreateDbContext();
        using var worker = new NotificationWorker(database, transport, clock);
        await worker.StartAsync(Ct);
        await WaitForDelay(1);
        Assert.Single(transport.Calls);

        await db.Database.ExecuteSqlRawAsync("PRAGMA query_only = ON", Ct);
        Assert.False(await db.Deliveries.AnyAsync(Ct));
        clock.Advance(TimeSpan.FromSeconds(1));
        await WaitForDelay(2);
        Assert.Single(transport.Calls);

        await db.Database.ExecuteSqlRawAsync("PRAGMA query_only = OFF", Ct);
        clock.Advance(TimeSpan.FromSeconds(2));
        await WaitForDelay(4);
        await worker.StopAsync(Ct);
        Assert.Equal(2, transport.Calls.Count);
    }

    [Fact]
    public async Task MissingTableBlocksIntakeUntilRestoredAndShutdownCancelsSubscription()
    {
        await using var db = database.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE Deliveries RENAME TO Offline", Ct);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Run = (_, _, token) =>
        {
            started.SetResult();
            return Task.Delay(Timeout.Infinite, token);
        };
        using var worker = new NotificationWorker(database, transport, clock);
        await worker.StartAsync(Ct);
        await WaitForDelay(1);
        Assert.Empty(transport.Calls);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE Offline RENAME TO Deliveries", Ct);
        clock.Advance(TimeSpan.FromSeconds(1));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        clock.Advance(TimeSpan.FromMinutes(1));
        await worker.StopAsync(Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(("notification.reservations.v1", (ushort)1), Assert.Single(transport.Calls));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReconnectUsesBoundedBackoffUntilSettlementAndStopsDuringDelay(bool reject)
    {
        using var worker = new NotificationWorker(database, transport, clock);
        await worker.StartAsync(Ct);
        foreach (var seconds in new[] { 1, 2, 4, 8, 16, 30, 30 })
        {
            await WaitForDelay(seconds);
            clock.Advance(TimeSpan.FromSeconds(seconds));
        }
        await WaitForDelay(30);
        transport.Run = (acknowledged, rejected, _) =>
        {
            (reject ? rejected : acknowledged)();
            return Task.CompletedTask;
        };
        clock.Advance(TimeSpan.FromSeconds(30));
        await WaitForDelay(1);
        await worker.StopAsync(Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(9, transport.Calls.Count);
    }

    public void Dispose() => database.Dispose();
}
