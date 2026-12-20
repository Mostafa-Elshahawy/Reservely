using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Contracts;
using Reservely.Messaging;
using Reservely.Notification.IntegrationTests.Infrastructure;
using Reservely.Notification.Worker.Consumption;
using Reservely.Notification.Worker.Domain;
using Reservely.Notification.Worker.Delivery;
using DeliveryDecision = Reservely.Messaging.DeliveryDecision;
using static Reservely.Notification.IntegrationTests.Infrastructure.NoticeFixture;

namespace Reservely.Notification.IntegrationTests;

public sealed class NotificationInboxTests : IDisposable
{
    private readonly NotificationDatabase database = new();
    private readonly ManualClock clock = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private int retries;
    private ServiceProvider? services;

    private InboxConsumer Consumer(ScriptedSender sender, DateTime? cutoff = null)
    {
        services = new ServiceCollection().AddScoped<IInboxTransaction>(_ =>
            new NotificationInbox(new(database), new(new(database, clock), sender, clock), cutoff ?? Now))
            .BuildServiceProvider();
        return new(services.GetRequiredService<IServiceScopeFactory>(), (_, _) =>
        {
            retries++;
            return Task.CompletedTask;
        });
    }

    private static Delivery Sample()
    {
        var body = EventCodec.Encode(Message());
        return new(Queue, "reservation.booking.confirmed.v1", body, EventCodec.Headers(body));
    }

    [Fact]
    public async Task ExhaustionRejectsOriginalAndReplayWithoutOuterRetries()
    {
        var sender = new ScriptedSender(Enumerable.Repeat(SendOutcome.Transient, 4).ToArray());
        var consumer = Consumer(sender);
        var item = Sample();
        var result = consumer.HandleAsync(item, Ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        foreach (var seconds in new[] { 1, 2, 4 })
        {
            var delay = TimeSpan.FromSeconds(seconds);
            while (clock.NextDueUtc != clock.GetUtcNow() + delay)
            {
                Assert.False(result.IsCompleted);
                deadline.Token.ThrowIfCancellationRequested();
                await Task.Yield();
            }
            clock.Advance(delay);
        }
        Assert.Equal(DeliveryDecision.RejectToDeadLetter, await result.WaitAsync(deadline.Token));
        Assert.Equal(4, sender.Calls.Count);
        Assert.Equal(DeliveryDecision.RejectToDeadLetter, await consumer.HandleAsync(item, Ct));
        Assert.Equal(4, sender.Calls.Count);
        Assert.Equal(0, retries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SuccessOrSuppressionAcknowledgesReplayWithoutSendingAgain(bool suppressed)
    {
        var sender = new ScriptedSender(SendOutcome.Simulated);
        var consumer = Consumer(sender, suppressed ? Now.AddSeconds(1) : Now);
        var item = Sample();
        Assert.Equal(DeliveryDecision.Ack, await consumer.HandleAsync(item, Ct));
        Assert.Equal(DeliveryDecision.Ack, await consumer.HandleAsync(item, Ct));
        Assert.Equal(DeliveryDecision.RejectToDeadLetter,
            await consumer.HandleAsync(item with { Payload = [.. item.Payload, 32] }, Ct));
        Assert.Equal(suppressed ? 0 : 1, sender.Calls.Count);
        Assert.Equal(0, retries);
    }

    [Fact]
    public async Task MissingSqlTableLeavesDeliveryUnsettledWithoutRetry()
    {
        await using var db = database.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync("DROP TABLE Deliveries", Ct);
        var sender = new ScriptedSender(SendOutcome.Simulated);
        Assert.Equal(DeliveryDecision.LeaveUnacked, await Consumer(sender).HandleAsync(Sample(), Ct));
        Assert.Empty(sender.Calls);
        Assert.Equal(0, retries);
    }

    [Fact]
    public async Task BadHeadersRejectBeforeSend()
    {
        var sender = new ScriptedSender(SendOutcome.Simulated);
        var item = Sample() with { Headers = new Dictionary<string, string>() };
        Assert.Equal(DeliveryDecision.RejectToDeadLetter, await Consumer(sender).HandleAsync(item, Ct));
        Assert.Empty(sender.Calls);
    }

    public void Dispose()
    {
        services?.Dispose();
        database.Dispose();
    }
}
