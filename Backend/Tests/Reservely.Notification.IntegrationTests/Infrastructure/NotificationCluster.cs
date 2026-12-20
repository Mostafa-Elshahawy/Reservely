using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using RabbitMQ.Client;
using Reservely.Contracts;
using Reservely.Messaging;
using Reservely.Messaging.RabbitMq;
using Reservely.Notification.Worker;
using Reservely.Notification.Worker.Delivery;
using Reservely.Notification.Worker.Domain;
using Reservely.Notification.Worker.Persistence;
using Reservely.Reservation.Infrastructure.Persistence;
using Reservely.Reservation.Infrastructure.Transactions;

namespace Reservely.Notification.IntegrationTests.Infrastructure;

internal sealed class NotificationCluster : IAsyncDisposable
{
    private const string Source = NoticeFixture.Queue;
    private const string Dead = Source + ".dead";
    private readonly CancellationTokenSource deadline =
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    private readonly List<IHost> hosts = [];
    private readonly SqlFault fault = new();
    private readonly RetryGate gate = new(TimeProvider.System);
    private readonly RabbitPublisher publisher;
    private readonly HttpClient management;
    private readonly string vhost;
    private readonly Queue<SendOutcome> script;
    private readonly TaskCompletionSource paired = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool pairDeliveries;
    public bool FailFirstDeliveryOnly { get; init; }
    private IConnection? observer;
    private IChannel channel = null!;
    private int acknowledged, rejected;
    public CancellationToken Token => deadline.Token;
    public NotificationDbContext Db { get; }
    public ConcurrentQueue<EmailMessage> Calls { get; } = new();
    public ConcurrentQueue<KeyValuePair<Guid, int>> Intake { get; } = new();
    public volatile bool FailFinalization;
    public volatile bool FailAfterCommit;

    private static string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
        ? value : throw new InvalidOperationException($"Missing {key}");

    private static string Sql(string user, string passwordVariable) => new SqlConnectionStringBuilder
    {
        DataSource = "127.0.0.1,1433", InitialCatalog = "ReservelyDB", UserID = user,
        Password = Required(passwordVariable), TrustServerCertificate = true
    }.ConnectionString;

    private static string WorkerSql => Sql("reservely_notification", "NOTIFICATION_DB_PASSWORD");

    private string Endpoint(string user, string passwordVariable) =>
        $"amqp://{user}:{Uri.EscapeDataString(Required(passwordVariable))}@127.0.0.1:5672/{Uri.EscapeDataString(vhost)}";

    public NotificationCluster(params SendOutcome[] outcomes)
    {
        var run = Required("GITHUB_RUN_ID");
        var attempt = Required("GITHUB_RUN_ATTEMPT");
        vhost = Required("MESSAGING_TEST_VHOST");
        if (!NotificationFactAttribute.Enabled || !run.All(char.IsAsciiDigit) || !attempt.All(char.IsAsciiDigit) ||
            vhost != $"/reservely-ci-{run}-{attempt}" || Required("MESSAGING_TEST_MANAGEMENT") != "http://127.0.0.1:15672")
            throw new InvalidOperationException("Expected disposable Notification CI resources.");

        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        script = new(outcomes);
        Db = new(new DbContextOptionsBuilder<NotificationDbContext>().UseSqlServer(WorkerSql).Options);
        publisher = new(new BrokerOptions(Endpoint("reservation_publisher", "RESERVATION_AMQP_PASSWORD"), true));
        management = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:15672/api/queues/{Uri.EscapeDataString(vhost)}/")
        };
        var credentials = "ci_provisioner:" + Required("RABBITMQ_DEFAULT_PASS");
        management.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials)));
    }

    public async Task StartAsync(int workers = 1, bool holdRetry = false, bool pairDeliveries = false)
    {
        this.pairDeliveries = pairDeliveries;
        observer = await new ConnectionFactory
        {
            Uri = new(Endpoint("ci_provisioner", "RABBITMQ_DEFAULT_PASS")), AutomaticRecoveryEnabled = false
        }.CreateConnectionAsync(Token);
        channel = await observer.CreateChannelAsync(cancellationToken: Token);
        await CheckQueuesAsync(0, 0);
        for (var i = 1; i <= workers; i++)
        {
            var worker = i;
            var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
            {
                DisableDefaults = true, EnvironmentName = Environments.Development
            });
            builder.Configuration["ConnectionStrings:ReservelyDB"] = WorkerSql;
            builder.Configuration["Notification:Enabled"] = "true";
            builder.Configuration["Notification:ActivationUtc"] = "2020-01-01T00:00:00Z";
            builder.Configuration["Messaging:Uri"] = Endpoint("notification_reader", "NOTIFICATION_AMQP_PASSWORD");
            NotificationHost.Configure(builder);
            var services = builder.Services;
            services.ConfigureDbContext<NotificationDbContext>(o => o.AddInterceptors(fault), ServiceLifetime.Singleton);
            if (holdRetry)
            {
                // Worker readiness and reconnect delays always run on the production clock.
                services.AddScoped(sp => new AttemptStore(sp.GetRequiredService<IDbContextFactory<NotificationDbContext>>(), gate));
                services.AddScoped(sp => new DeliveryProcessor(sp.GetRequiredService<AttemptStore>(),
                    sp.GetRequiredService<IEmailSender>(), gate));
            }
            services.AddSingleton<IEmailSender>(new ScriptedSender(SendAsync));
            var inbox = services.Single(s => s.ServiceType == typeof(IInboxTransaction)).ImplementationFactory!;
            services.AddScoped<IInboxTransaction>(sp => new ObservedInbox((IInboxTransaction)inbox(sp), this, worker));
            services.AddSingleton<RabbitConsumer>();
            services.AddSingleton<ISerialSubscription>(sp => new ObservedSubscription(sp.GetRequiredService<RabbitConsumer>(), this));
            var host = builder.Build();
            hosts.Add(host);
            await host.StartAsync(Token);
        }
        await UntilAsync(async () => (await channel.QueueDeclarePassiveAsync(Source, Token)).ConsumerCount == workers);
    }

    private Task<SendResult> SendAsync(EmailMessage message, CancellationToken ct)
    {
        lock (script)
        {
            Calls.Enqueue(message);
            if (FailFinalization) BlockSql();
            // A requeued original and a healthy message may arrive in either order.
            var other = FailFirstDeliveryOnly && Calls.First().DeliveryKey != message.DeliveryKey;
            var outcome = !other && script.TryDequeue(out var next) ? next : SendOutcome.Simulated;
            if (outcome == SendOutcome.Transient) gate.Freeze();
            return Task.FromResult(new SendResult(outcome, outcome == SendOutcome.Simulated ? "ci-accepted" : null));
        }
    }

    private sealed class ObservedInbox(IInboxTransaction inner, NotificationCluster cluster, int worker) : IInboxTransaction
    {
        public async Task<InboxResult> ApplyOnceAsync(string consumer, EventEnvelope<JsonElement> message,
            ReadOnlyMemory<byte> hash, CancellationToken ct)
        {
            cluster.Intake.Enqueue(new(message.MessageId, worker));
            if (cluster.pairDeliveries)
            {
                if (cluster.Intake.Count >= 2) cluster.paired.TrySetResult();
                await cluster.paired.Task.WaitAsync(cluster.Token);
            }
            var result = await inner.ApplyOnceAsync(consumer, message, hash, ct);
            if (cluster.FailAfterCommit)
            {
                cluster.FailAfterCommit = false;
                throw new InboxUnavailableException();
            }
            return result;
        }
    }

    private sealed class ObservedSubscription(ISerialSubscription inner, NotificationCluster cluster) : ISerialSubscription
    {
        public Task SubscribeAsync(string queue, ushort prefetch, Action ack, Action reject, CancellationToken ct) =>
            inner.SubscribeAsync(queue, prefetch,
                () => { ack(); Interlocked.Increment(ref cluster.acknowledged); },
                () => { reject(); Interlocked.Increment(ref cluster.rejected); }, ct);
    }

    private sealed class SqlFault : DbConnectionInterceptor
    {
        public volatile bool Blocked;
        public int Failures;

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,
            ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!Blocked) return ValueTask.FromResult(result);
            Interlocked.Increment(ref Failures);
            throw new IOException("Simulated worker SQL outage.");
        }
    }

    // Freeze before FinishAsync records the first transient so even a slow commit leaves a full retry delay.
    internal sealed class RetryGate(TimeProvider wall) : TimeProvider
    {
        private readonly Lock sync = new();
        private DateTimeOffset? frozen;
        public readonly TaskCompletionSource Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private ITimer? heldTimer;

        public override DateTimeOffset GetUtcNow()
        {
            lock (sync) return frozen ?? wall.GetUtcNow();
        }

        public void Freeze()
        {
            lock (sync)
                if (!Held.Task.IsCompleted) frozen ??= wall.GetUtcNow();
        }

        public void Release()
        {
            lock (sync)
            {
                frozen = null;
                heldTimer?.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
                heldTimer = null;
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (sync)
            {
                if (frozen == null || dueTime != TimeSpan.FromSeconds(1) || Held.Task.IsCompleted)
                    return System.CreateTimer(callback, state, dueTime, period);
                heldTimer = System.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
                Held.SetResult();
                return heldTimer;
            }
        }
    }

    public Task Retry => gate.Held.Task;
    public void ResumeRetry() => gate.Release();

    public void BlockSql() => fault.Blocked = true;
    public void RestoreSql() => FailFinalization = fault.Blocked = false;

    public async Task WaitForPauseAsync(int ready)
    {
        await UntilAsync(() => Task.FromResult(Volatile.Read(ref fault.Failures) >= 2));
        await CheckQueuesAsync(ready, 0);
        Assert.Equal(0, acknowledged + rejected);
    }

    public async Task<Claim> PublishAsync(int id, bool cancelled = false)
    {
        var message = NoticeFixture.Message(cancelled, id);
        var claim = new Claim(message.MessageId, Guid.NewGuid(), EventRoutes.For(message.EventType, 1),
            EventCodec.Encode(message), 0);
        await PublishAsync(claim);
        return claim;
    }

    public async Task PublishAsync(Claim claim) =>
        Assert.Equal(PublishOutcome.Confirmed, await publisher.PublishAsync(claim, Token));

    private async Task UntilAsync(Func<Task<bool>> condition)
    {
        while (!await condition()) await Task.Delay(100, Token);
    }

    public Task WaitForSettlementsAsync(int count) =>
        UntilAsync(() => Task.FromResult(Volatile.Read(ref acknowledged) + Volatile.Read(ref rejected) >= count));

    private async Task<bool> MatchesAsync(string queue, int ready)
    {
        var state = await channel.QueueDeclarePassiveAsync(queue, Token);
        if (state.MessageCount != ready || state.ConsumerCount != 0) return false;
        var stats = await management.GetFromJsonAsync<JsonElement>(queue, Token);
        return stats.TryGetProperty("messages_ready", out var count) && count.GetInt32() == ready &&
            stats.TryGetProperty("messages_unacknowledged", out var unacked) && unacked.GetInt32() == 0;
    }

    private Task CheckQueuesAsync(int ready, int dead) =>
        UntilAsync(async () => await MatchesAsync(Source, ready) && await MatchesAsync(Dead, dead));

    public async Task FenceAsync(int accepted, params Claim[] dead)
    {
        await WaitForSettlementsAsync(accepted + dead.Length);
        await StopAsync();
        Assert.Equal(accepted, acknowledged);
        Assert.Equal(dead.Length, rejected);
        await CheckQueuesAsync(0, dead.Length);
        var expected = dead.ToDictionary(c => c.MessageId.ToString());
        foreach (var _ in dead)
        {
            var item = await channel.BasicGetAsync(Dead, autoAck: false, Token);
            Assert.NotNull(item);
            Assert.True(expected.Remove(item.BasicProperties.MessageId!, out var claim));
            Assert.Equal(claim.Payload, item.Body.ToArray());
            await channel.BasicAckAsync(item.DeliveryTag, false, Token);
        }
        if (dead.Length > 0) await CheckQueuesAsync(0, 0);
    }

    public Task<NotificationDelivery> DeliveryAsync(int id) => Db.Deliveries.AsNoTracking()
        .SingleAsync(d => d.ReservationId == id && d.Revision == 1, Token);

    public async Task<NotificationDelivery> VerifyAsync(int id, DeliveryState state, params SendOutcome[] history)
    {
        var delivery = await DeliveryAsync(id);
        Assert.Equal(state, delivery.State);
        var attempts = await Db.Attempts.AsNoTracking().Where(a => a.DeliveryId == delivery.Id)
            .OrderBy(a => a.Ordinal).ToArrayAsync(Token);
        Assert.Equal(Enumerable.Range(1, history.Length), attempts.Select(a => a.Ordinal));
        Assert.Equal(history.Select(o => o.ToString()), attempts.Select(a => a.Outcome));
        Assert.Equal(history.Length, Calls.Count(c => c.DeliveryKey == delivery.Id));
        return delivery;
    }

    public ReservationDbContext Reservations() => new(new DbContextOptionsBuilder<ReservationDbContext>()
        .UseSqlServer(Sql("reservely_backend", "BACKEND_DB_PASSWORD"),
            o => o.MigrationsHistoryTable(ReservationPersistence.MigrationsHistoryTable, ReservationPersistence.Schema)).Options);

    public async Task<(int, Claim)> BookAsync()
    {
        await using var db = Reservations();
        await db.Database.MigrateAsync(Token);
        using var http = new HttpClient(new InventoryReply()) { BaseAddress = new Uri("http://inventory.invalid") };
        var workflow = new BookingWorkflow(db, new InventoryClient(http), TimeProvider.System, NullLogger<BookingWorkflow>.Instance);
        var result = await workflow.SubmitAsync("ci-owner", Guid.NewGuid(), new(7, 2, 0, 125.50m), null, Token);
        Assert.Equal(201, result.Status);
        var id = result.Id!.Value;
        var row = await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.AggregateId == id, Token);
        return (id, new(row.MessageId, Guid.NewGuid(), EventRoutes.For(row.EventType, 1), row.Payload, 0));
    }

    private sealed class InventoryReply : HttpMessageHandler
    {
        private readonly Guid holdId = Guid.NewGuid();
        private readonly DateTime departure = DateTime.UtcNow.AddDays(3);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var confirm = request.RequestUri!.AbsolutePath.EndsWith("/confirm", StringComparison.Ordinal);
            return new(confirm ? HttpStatusCode.OK : HttpStatusCode.Created)
            {
                Content = JsonContent.Create(new
                {
                    reservationId = body.GetProperty("reservationId").GetGuid(), holdId,
                    state = confirm ? "confirmed" : "active", unitPrice = 125.50m,
                    expiresAtUtc = DateTime.UtcNow.AddMinutes(5),
                    snapshot = new
                    {
                        airline = "CI", flightNumber = "CI42", flightStatusCode = "scheduled",
                        departureLounge = 1, arrivalLounge = 2, departureTime = departure, arrivalTime = departure.AddHours(2),
                        departureAirportName = "Origin", arrivalAirportName = "Destination",
                        departureCity = "A", arrivalCity = "B", departureCountry = "AA", arrivalCountry = "BB"
                    }
                })
            };
        }
    }

    private async Task StopAsync()
    {
        foreach (var host in hosts)
        {
            try { await host.StopAsync(TimeSpan.FromSeconds(10)); }
            finally { host.Dispose(); }
        }
        hosts.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        paired.TrySetCanceled();
        RestoreSql();
        ResumeRetry();
        await StopAsync();
        if (channel != null) await channel.DisposeAsync();
        if (observer != null) await observer.DisposeAsync();
        management.Dispose();
        await publisher.DisposeAsync();
        await Db.DisposeAsync();
        deadline.Dispose();
    }
}
