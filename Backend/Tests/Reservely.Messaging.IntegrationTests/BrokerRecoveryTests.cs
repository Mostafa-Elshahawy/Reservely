using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using Reservely.Contracts;
using Reservely.Messaging.IntegrationTests.Infrastructure;
using static Reservely.Messaging.IntegrationTests.Infrastructure.BrokerFixture;

namespace Reservely.Messaging.IntegrationTests;

[Collection("MessagingSql")]
public sealed class BrokerRecoveryTests
{
    public static bool Enabled => Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MESSAGING_TEST_AMQP"));

    [Fact(Skip = Skip, SkipUnless = nameof(Enabled))]
    public async Task OutageDrainsAfterRestart()
    {
        await using var broker = await BrokerFixture.OpenAsync();
        var retained = DispatcherTests.Sample();
        await broker.PublishAsync(retained);
        await broker.SignalAsync("stop", "stopped");
        try
        {
            await broker.SaveAsync();
            await broker.DispatchAsync(PublishOutcome.Unknown, 1);
        }
        finally { await broker.SignalAsync("start", "started"); }

        await using var channel = await broker.ChannelAsync();
        await broker.ReadAsync(channel, Source, retained);
        await broker.DispatchAsync(PublishOutcome.Confirmed, 2);
        await broker.ReadAsync(channel, Source, broker.Item);
        Assert.Empty(await broker.Store.DueAsync(50, broker.Ct));
    }

    [Fact(Skip = Skip, SkipUnless = nameof(Enabled))]
    public async Task MissingBindingReturnsToOutbox()
    {
        await using var broker = await BrokerFixture.OpenAsync();
        await using var channel = await broker.ChannelAsync();
        var route = broker.Item.Route;
        await broker.SaveAsync();
        await channel.QueueUnbindAsync(Source, Events, route, cancellationToken: broker.Ct);
        try { await broker.DispatchAsync(PublishOutcome.Returned, 1); }
        finally { await channel.QueueBindAsync(Source, Events, route, cancellationToken: broker.Ct); }
        await broker.DispatchAsync(PublishOutcome.Confirmed, 2);
        await broker.ReadAsync(channel, Source, broker.Item);
    }

    [Fact(Skip = Skip, SkipUnless = nameof(Enabled))]
    public async Task FullQueueRetainsOutbox()
    {
        await using var broker = await BrokerFixture.OpenAsync();
        await using var channel = await broker.ChannelAsync();
        const string tiny = "ci.capacity";
        var route = broker.Item.Route;
        var ct = broker.Ct;
        await channel.QueueDeclareAsync(tiny, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-queue-type"] = "quorum", ["x-max-length"] = 1, ["x-overflow"] = "reject-publish"
            }, cancellationToken: ct);
        await channel.QueueUnbindAsync(Source, Events, route, cancellationToken: ct);
        try
        {
            await channel.QueueBindAsync(tiny, Events, route, cancellationToken: ct);
            var first = DispatcherTests.Sample();
            await broker.PublishAsync(first);
            // Quorum queues can overshoot capacity before flow control reaches the publisher.
            for (var i = 0; i < 30; i++)
            {
                var result = await broker.Publisher.PublishAsync(ClaimFor(DispatcherTests.Sample()), ct);
                if (result == PublishOutcome.Nacked) break;
                Assert.Equal(PublishOutcome.Confirmed, result);
                await Task.Delay(100, ct);
            }
            await broker.SaveAsync();
            await broker.DispatchAsync(PublishOutcome.Nacked, 1);
            await broker.ReadAsync(channel, tiny, first);
        }
        finally
        {
            await channel.QueueBindAsync(Source, Events, route, cancellationToken: ct);
            await channel.QueueDeleteAsync(tiny, false, false, cancellationToken: ct);
        }
        await broker.DispatchAsync(PublishOutcome.Confirmed, 2);
        await broker.ReadAsync(channel, Source, broker.Item);
    }

    [Fact(Skip = Skip, SkipUnless = nameof(Enabled))]
    public async Task CrashAfterConfirmReusesId()
    {
        await using var broker = await BrokerFixture.OpenAsync();
        await using var channel = await broker.ChannelAsync();
        await broker.SaveAsync();
        var ct = broker.Ct;
        await broker.WaitUntilDueAsync();
        var claim = await broker.Store.TryClaimAsync(broker.Item.MessageId, ct);
        Assert.NotNull(claim);
        await using (var lost = broker.NewPublisher())
            Assert.Equal(PublishOutcome.Confirmed, await lost.PublishAsync(claim, ct));
        await broker.ReadAsync(channel, Source, broker.Item);
        Assert.Null(await broker.Store.TryClaimAsync(claim.MessageId, ct));
        // Simulate the elapsed lease after the publishing process exits without finishing SQL.
        Assert.Equal(1, await broker.Db.OutboxMessages
            .Where(x => x.MessageId == claim.MessageId && x.LeaseToken == claim.LeaseToken && x.PublishedUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LeaseUntilUtc, DateTime.UtcNow.AddMinutes(-1)), ct));
        await broker.DispatchAsync(PublishOutcome.Confirmed, 2);
        await broker.ReadAsync(channel, Source, broker.Item);
    }

    [Fact(Skip = Skip, SkipUnless = nameof(Enabled))]
    public async Task ConsumerCrashAfterCommitHasOneEffect()
    {
        await using var broker = await BrokerFixture.OpenAsync();
        await using var channel = await broker.ChannelAsync();
        await broker.PublishAsync(broker.Item);
        await broker.ConsumeAsync(channel, crash: true);
        Assert.Equal(InboxResult.Applied, broker.LastResult);
        await broker.AssertEffectsAsync(1);
        var copy = await broker.ReadAsync(channel, Source, broker.Item, ack: false);
        Assert.True(copy.Redelivered);
        await channel.BasicNackAsync(copy.DeliveryTag, false, requeue: true, broker.Ct);
        // The stop marker uses another connection. Wait for the requeue to become visible first.
        using var requeue = CancellationTokenSource.CreateLinkedTokenSource(broker.Ct);
        requeue.CancelAfter(TimeSpan.FromSeconds(15));
        while (await channel.MessageCountAsync(Source, requeue.Token) == 0)
            await Task.Delay(100, requeue.Token);
        await broker.ConsumeAsync(channel);
        Assert.Equal(InboxResult.Duplicate, broker.LastResult);
        await broker.AssertEffectsAsync(1);
        Assert.Equal(1, broker.Attempts);
        Assert.Null(await channel.BasicGetAsync(Dead, false, broker.Ct));
    }

    [Fact(Skip = Skip, SkipUnless = nameof(Enabled))]
    public async Task PoisonSurvivesDeadQueueOutage()
    {
        await using var broker = await BrokerFixture.OpenAsync();
        await using var channel = await broker.ChannelAsync();
        await channel.QueueUnbindAsync(Dead, DeadExchange, Source, cancellationToken: broker.Ct);
        try
        {
            await broker.PublishAsync(broker.Item);
            await broker.ConsumeAsync(channel, poison: true);
            Assert.Equal(4, broker.Attempts);
            await broker.AssertEffectsAsync(0);
            Assert.Null(await channel.BasicGetAsync(Dead, false, broker.Ct));
        }
        finally { await channel.QueueBindAsync(Dead, DeadExchange, Source, cancellationToken: broker.Ct); }
        // The broker can take over 90 seconds to rediscover a restored dead-letter route.
        await broker.ReadAsync(channel, Dead, broker.Item, maxWait: TimeSpan.FromMinutes(3));
    }

    [Fact(Skip = Skip, SkipUnless = nameof(Enabled))]
    public async Task RedrivePreservesIdentity()
    {
        await using var broker = await BrokerFixture.OpenAsync();
        await using var channel = await broker.ChannelAsync();
        await broker.PublishAsync(broker.Item);
        await broker.ConsumeAsync(channel, poison: true);
        await broker.AssertEffectsAsync(0);
        var dead = await broker.ReadAsync(channel, Dead, broker.Item, ack: false);
        var envelope = EventCodec.Decode(dead.Body);
        var route = EventRoutes.For(envelope.EventType, envelope.ContractVersion);
        var claim = new Claim(envelope.MessageId, Guid.NewGuid(), route, dead.Body.ToArray(), 1);
        Assert.Equal(PublishOutcome.Confirmed, await broker.Publisher.PublishAsync(claim, broker.Ct));
        await channel.BasicAckAsync(dead.DeliveryTag, false, broker.Ct);
        Assert.Null(await channel.BasicGetAsync(Dead, false, broker.Ct));
        await broker.ConsumeAsync(channel);
        Assert.Equal(InboxResult.Applied, broker.LastResult);
        await broker.AssertEffectsAsync(1);
        Assert.Equal(5, broker.Attempts);
    }
}
