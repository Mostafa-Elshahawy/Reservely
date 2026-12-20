using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Contracts;
using Reservely.Reservation.Infrastructure.Persistence;

namespace Reservely.Messaging.IntegrationTests;

public class ConsumerTests
{
    [Theory]
    [InlineData(false, null, 8)]
    [InlineData(true, null, 1)]
    [InlineData(false, (ushort)1, 1)]
    public void PrefetchPreservesDefaultAndSearchDrain(bool drain, ushort? requested, ushort expected) =>
        Assert.Equal(expected, RabbitMq.RabbitConsumer.ResolvePrefetch(drain, requested));

    private sealed class UnavailableInbox : IInboxTransaction
    {
        public int Attempts;
        public Task<InboxResult> ApplyOnceAsync(string consumer, EventEnvelope<System.Text.Json.JsonElement> message,
            ReadOnlyMemory<byte> hash, CancellationToken ct) =>
            ++Attempts == 1 ? throw new InboxUnavailableException() : Task.FromResult(InboxResult.Applied);
    }

    [Fact]
    public async Task Dependency_outage_stops_intake_without_poison_retries()
    {
        var ct = TestContext.Current.CancellationToken;
        var inbox = new UnavailableInbox();
        await using var services = new ServiceCollection().AddSingleton<IInboxTransaction>(inbox).BuildServiceProvider();
        var consumer = new InboxConsumer(services.GetRequiredService<IServiceScopeFactory>(), (_, _) => Task.CompletedTask);
        var item = DispatcherTests.Sample();
        var delivery = new Delivery("search", item.Route, item.Payload, EventCodec.Headers(item.Payload));
        Assert.Equal(DeliveryDecision.LeaveUnacked, await consumer.HandleAsync(delivery, ct));
        Assert.Equal(1, inbox.Attempts);
        Assert.Equal(DeliveryDecision.Ack, await consumer.HandleAsync(delivery, ct));
    }

    private sealed class Effect : IEventHandler<ReservationDbContext>
    {
        public int Attempts;
        public int Failures;
        public async Task HandleAsync(ReservationDbContext db, EventEnvelope<System.Text.Json.JsonElement> message, CancellationToken ct)
        {
            await db.Database.ExecuteSqlRawAsync("INSERT INTO Effects VALUES (1)", ct);
            if (++Attempts <= Failures) throw new IOException("simulated outage");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public async Task CommitsOnlyOnceAcrossRedelivery(int failures)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var effect = new Effect { Failures = failures };
        await using var services = new ServiceCollection()
            .AddDbContext<ReservationDbContext>(o => o.UseSqlite(connection))
            .AddSingleton<IEventHandler<ReservationDbContext>>(effect)
            .AddSingleton(TimeProvider.System)
            .AddScoped<IInboxTransaction, InboxTransaction<ReservationDbContext>>()
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
        await db.Database.EnsureCreatedAsync(ct);
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE Effects (Value INTEGER)", ct);
        var consumer = new InboxConsumer(services.GetRequiredService<IServiceScopeFactory>(), (_, _) => Task.CompletedTask);
        var item = DispatcherTests.Sample();
        var delivery = new Delivery("notify", item.Route, item.Payload, EventCodec.Headers(item.Payload));
        var first = await consumer.HandleAsync(delivery, ct);
        Task<int> CountAsync() => db.Database.SqlQueryRaw<int>("SELECT count(*) AS Value FROM Effects").SingleAsync(ct);
        if (failures == 4)
        {
            Assert.Equal(DeliveryDecision.RejectToDeadLetter, first);
            Assert.Equal(4, effect.Attempts);
            Assert.Equal(0, await CountAsync());
            Assert.Empty(await db.InboxMessages.ToListAsync(ct));
            return;
        }
        Assert.Equal(DeliveryDecision.Ack, first);
        Assert.Equal(first, await consumer.HandleAsync(delivery, ct));
        Assert.Equal(1, await CountAsync());
        Assert.Equal(failures + 1, effect.Attempts);
        Assert.Equal(DeliveryDecision.RejectToDeadLetter, await consumer.HandleAsync(delivery with
            { Payload = [.. delivery.Payload, 32] }, ct));
        Assert.Equal(DeliveryDecision.RejectToDeadLetter, await consumer.HandleAsync(delivery with { Route = "wrong" }, ct));
        Assert.Equal(first, await consumer.HandleAsync(delivery with { ConsumerName = "other" }, ct));
        Assert.Equal(2, await CountAsync());
    }
}
