using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RabbitMQ.Client;
using Reservely.Contracts;
using Reservely.Messaging.RabbitMq;
using Reservely.Reservation.Infrastructure.Persistence;

namespace Reservely.Messaging.IntegrationTests.Infrastructure;

internal sealed class BrokerFixture : IAsyncDisposable
{
    public const string Source = "notification.reservations.v1";
    public const string Dead = Source + ".dead";
    public const string DeadExchange = "reservely.dead";
    public const string Events = TopologyManifest.Events;
    public const string Skip = "Requires disposable CI RabbitMQ and SQL Server";

    private static string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
        ? value : throw new InvalidOperationException($"Missing {key}");

    private readonly CancellationTokenSource deadline =
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    public CancellationToken Ct => deadline.Token;
    private readonly BrokerOptions options = new(Required("MESSAGING_TEST_AMQP"), allowInsecure: true);
    private readonly ServiceProvider services;
    private readonly Effect effect = new();
    private IConnection? connection;
    public RabbitPublisher Publisher { get; }
    public RabbitPublisher NewPublisher()
    {
        var endpoint = new UriBuilder(options.Uri)
        {
            UserName = "reservation_publisher",
            Password = Uri.EscapeDataString(Required("RESERVATION_AMQP_PASSWORD"))
        };
        return new(new BrokerOptions(endpoint.Uri.AbsoluteUri, allowInsecure: true));
    }
    public ReservationDbContext Db { get; }
    public OutboxStore<ReservationDbContext> Store { get; }
    public OutboxMessage Item { get; } = DispatcherTests.Sample(Random.Shared.Next(1, int.MaxValue));
    public int Attempts => effect.Attempts;
    public InboxResult? LastResult => effect.Result;

    private BrokerFixture()
    {
        deadline.CancelAfter(TimeSpan.FromMinutes(4));
        var sql = new SqlConnectionStringBuilder(Required("RESERVATION_TEST_SQL"));
        var vhost = Required("MESSAGING_TEST_VHOST");
        if (!options.Uri.IsLoopback || !vhost.StartsWith("/reservely-ci-", StringComparison.Ordinal) ||
            RabbitConnection.Factory(options).VirtualHost != vhost ||
            sql.DataSource != "127.0.0.1,1433" || sql.InitialCatalog != "ReservelyDB")
            throw new InvalidOperationException("Expected isolated CI resources.");

        services = new ServiceCollection()
            .AddDbContext<ReservationDbContext>(o => o.UseSqlServer(sql.ConnectionString,
                s => s.MigrationsHistoryTable(ReservationPersistence.MigrationsHistoryTable, ReservationPersistence.Schema)))
            .AddSingleton(TimeProvider.System)
            .AddSingleton<IEventHandler<ReservationDbContext>>(effect)
            .AddScoped<InboxTransaction<ReservationDbContext>>()
            .AddScoped<IInboxTransaction>(s => new Barrier(s.GetRequiredService<InboxTransaction<ReservationDbContext>>(), effect))
            .BuildServiceProvider();
        Db = services.GetRequiredService<ReservationDbContext>();
        Store = new(Db, TimeProvider.System);
        Publisher = NewPublisher();
    }

    public static async Task<BrokerFixture> OpenAsync()
    {
        var fixture = new BrokerFixture();
        try
        {
            await fixture.VerifyQueueAsync();
            await fixture.Db.Database.MigrateAsync(fixture.Ct);
            await fixture.Db.Database.ExecuteSqlRawAsync("""
                IF OBJECT_ID('reservation.BrokerEffects', 'U') IS NULL
                    CREATE TABLE reservation.BrokerEffects(MessageId uniqueidentifier NOT NULL)
                """, fixture.Ct);
            return fixture;
        }
        catch
        {
            await fixture.DisposeAsync();
            throw;
        }
    }

    private async Task VerifyQueueAsync()
    {
        var origin = new Uri(Required("MESSAGING_TEST_MANAGEMENT"));
        if (!origin.IsLoopback || origin.Scheme != "http") throw new InvalidOperationException("Expected local management.");
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = origin };
        var credentials = Required("RABBITMQ_DEFAULT_USER") + ":" + Required("RABBITMQ_DEFAULT_PASS");
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials)));
        var vhost = Uri.EscapeDataString(Required("MESSAGING_TEST_VHOST"));
        using var result = JsonDocument.Parse(await http.GetStringAsync($"/api/queues/{vhost}/{Source}", Ct));
        Assert.Equal("quorum", result.RootElement.GetProperty("type").GetString());
        Assert.Equal(Source, result.RootElement.GetProperty("policy").GetString());
    }

    public async Task<IChannel> ChannelAsync()
    {
        connection ??= await RabbitConnection.Factory(options).CreateConnectionAsync(Ct);
        return await connection.CreateChannelAsync(cancellationToken: Ct);
    }

    public async Task SignalAsync(string request, string reply)
    {
        var directory = Required("RUNNER_TEMP");
        await File.WriteAllTextAsync(Path.Combine(directory, "messaging-" + request), "", Ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        while (!File.Exists(Path.Combine(directory, "messaging-" + reply)))
            await Task.Delay(200, timeout.Token);
    }

    public async Task SaveAsync()
    {
        Db.OutboxMessages.Add(Item);
        await Db.SaveChangesAsync(Ct);
        Db.ChangeTracker.Clear();
    }

    public async Task WaitUntilDueAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        while (!(await Store.DueAsync(50, timeout.Token)).Contains(Item.MessageId))
            await Task.Delay(100, timeout.Token);
    }

    public async Task DispatchAsync(PublishOutcome expected, int attempts)
    {
        await WaitUntilDueAsync();
        var dispatcher = new OutboxDispatcher(Store, Publisher, NullLogger<OutboxDispatcher>.Instance);
        await dispatcher.DispatchAsync(Ct);
        var row = await Db.OutboxMessages.AsNoTracking().SingleAsync(r => r.MessageId == Item.MessageId, Ct);
        Assert.Equal(attempts, row.Attempts);
        Assert.Null(row.LeaseToken);
        Assert.Equal(expected == PublishOutcome.Confirmed, row.PublishedUtc.HasValue);
        Assert.Equal(expected == PublishOutcome.Confirmed ? null : expected.ToString(), row.LastError);
    }

    public static Claim ClaimFor(OutboxMessage m) => new(m.MessageId, Guid.NewGuid(), m.Route, m.Payload, 1);

    public async Task PublishAsync(OutboxMessage item) =>
        Assert.Equal(PublishOutcome.Confirmed, await Publisher.PublishAsync(ClaimFor(item), Ct));

    public async Task<BasicGetResult> ReadAsync(IChannel channel, string queue, OutboxMessage expected,
        bool ack = true, TimeSpan? maxWait = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(maxWait ?? TimeSpan.FromSeconds(90));
        BasicGetResult? copy;
        while ((copy = await channel.BasicGetAsync(queue, autoAck: false, timeout.Token)) == null)
            await Task.Delay(100, timeout.Token);
        Assert.Equal(expected.MessageId.ToString(), copy.BasicProperties.MessageId);
        Assert.Equal(expected.Payload, copy.Body.ToArray());
        if (ack) await channel.BasicAckAsync(copy.DeliveryTag, false, Ct);
        return copy;
    }

    // A second delivery is a barrier on the same serial consumer channel. Cancel before
    // its ack, then retrieve it again to prove the preceding delivery has been settled.
    public async Task ConsumeAsync(IChannel channel, bool crash = false, bool poison = false)
    {
        var stop = crash ? Item : DispatcherTests.Sample();
        if (!crash) await PublishAsync(stop);
        using var run = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        run.CancelAfter(TimeSpan.FromSeconds(45));
        effect.Poison = poison ? Item.MessageId : null;
        effect.Stop = stop.MessageId;
        effect.Crash = crash;
        effect.Result = null;
        effect.Run = run;
        var consumer = new RabbitConsumer(options, new InboxConsumer(services.GetRequiredService<IServiceScopeFactory>()));
        await consumer.RunAsync(Source, run.Token);
        Assert.True(effect.Reached);
        effect.Reached = false;
        if (!crash)
        {
            Assert.True((await ReadAsync(channel, Source, stop)).Redelivered);
            Assert.Null(await channel.BasicGetAsync(Source, false, Ct));
        }
    }

    public async Task AssertEffectsAsync(int count)
    {
        var rows = await Db.InboxMessages.AsNoTracking().Where(x => x.MessageId == Item.MessageId).ToListAsync(Ct);
        Assert.Equal(count, rows.Count);
        if (count == 1)
        {
            Assert.Equal(Source, rows[0].ConsumerName);
            Assert.Equal(SHA256.HashData(Item.Payload), rows[0].PayloadHash);
        }
        Assert.Equal(count, await Db.Database.SqlQuery<int>(
            $"SELECT COUNT(*) AS [Value] FROM reservation.BrokerEffects WHERE MessageId = {Item.MessageId}").SingleAsync(Ct));
    }

    private sealed class Effect : IEventHandler<ReservationDbContext>
    {
        public Guid Stop;
        public Guid? Poison;
        public CancellationTokenSource Run = null!;
        public bool Reached;
        public bool Crash;
        public InboxResult? Result;
        public int Attempts;

        public async Task HandleAsync(ReservationDbContext db, EventEnvelope<JsonElement> message, CancellationToken ct)
        {
            Attempts++;
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO reservation.BrokerEffects VALUES ({message.MessageId})", ct);
            if (Poison == message.MessageId) throw new IOException("Simulated transient failure");
        }
    }

    private sealed class Barrier(InboxTransaction<ReservationDbContext> inner, Effect state) : IInboxTransaction
    {
        public async Task<InboxResult> ApplyOnceAsync(string consumer, EventEnvelope<JsonElement> message,
            ReadOnlyMemory<byte> hash, CancellationToken ct)
        {
            if (message.MessageId != state.Stop || state.Crash)
            {
                state.Result = await inner.ApplyOnceAsync(consumer, message, hash, ct);
                if (!state.Crash) return state.Result.Value;
            }
            state.Reached = true;
            state.Run.Cancel();
            return InboxResult.Applied;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (connection != null) await connection.DisposeAsync();
        await Publisher.DisposeAsync();
        await services.DisposeAsync();
        deadline.Dispose();
    }
}
