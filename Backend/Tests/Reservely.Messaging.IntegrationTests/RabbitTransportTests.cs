using RabbitMQ.Client.Exceptions;
using Reservely.Contracts;
using Reservely.Messaging.RabbitMq;

namespace Reservely.Messaging.IntegrationTests;

public sealed class RabbitTransportTests
{
    [Theory]
    [InlineData("amqp://test:placeholder@host/%2Freservely")]
    [InlineData("amqps://test:placeholder@host/other")]
    [InlineData("amqps://test:placeholder@host/%2Freservely?verify=false")]
    [InlineData("amqps://test:placeholder@host/%2Freservely#redirect")]
    [InlineData("amqps://host/%2Freservely")]
    [InlineData("amqps://guest:placeholder@host/%2Freservely")]
    [InlineData("amqps://test:placeholder@host/%2Freservely/other")]
    [InlineData("https://host/%2Freservely")]
    public void RejectsInsecureOrUnexpectedEndpoints(string uri)
    {
        var exception = Assert.Throws<ArgumentException>(() => new BrokerOptions(uri));
        Assert.DoesNotContain("placeholder", exception.Message);
    }

    [Fact]
    public void TlsValidatesBrokerNameAndUsesThePrivateVhost()
    {
        var options = new BrokerOptions("amqps://test:placeholder@broker/%2Freservely");
        var factory = RabbitConnection.Factory(options);
        Assert.Equal("/reservely", factory.VirtualHost);
        Assert.True(factory.Ssl.Enabled);
        Assert.Equal("broker", factory.Ssl.ServerName);
        Assert.Equal(System.Net.Security.SslPolicyErrors.None, factory.Ssl.AcceptablePolicyErrors);
    }

    private static readonly Claim Message = new(Guid.NewGuid(), Guid.NewGuid(), "inventory.flight.updated.v1", [1], 1);

    [Fact]
    public void PersistentDeliveryMatchesBodyAndRejectsConflictingProperties()
    {
        var bytes = EventCodec.Encode(new EventEnvelope<object>(Message.MessageId, "FlightUpdatedV1",
            1, "flight", 12, 2, DateTime.UtcNow, "op", Guid.NewGuid(), null,
            new { id = 12, revision = 2, isDeleted = true }));
        var claim = Message with { Payload = bytes };
        var properties = RabbitPublisher.Properties(claim);
        Assert.True(properties.Persistent);
        Assert.Equal("application/json", properties.ContentType);
        Assert.Equal(Message.MessageId.ToString(), properties.MessageId);
        Assert.Equal("FlightUpdatedV1", properties.Type);
        Assert.Equal("op", properties.CorrelationId);
        properties.Headers!["x-delivery-count"] = 2;
        properties.Headers["aggregateId"] = "12"u8.ToArray();
        var headers = RabbitConsumer.Headers(properties);
        Assert.NotNull(headers);
        Assert.Equal("12", headers["aggregateId"]);
        Assert.DoesNotContain("x-delivery-count", headers.Keys);
        properties.MessageId = Guid.NewGuid().ToString();
        Assert.Null(RabbitConsumer.Headers(properties));
        Assert.Throws<InvalidDataException>(() => RabbitPublisher.Properties(claim with { Route = "other" }));
    }

    [Theory]
    [InlineData(true, PublishOutcome.Returned)]
    [InlineData(false, PublishOutcome.Nacked)]
    public async Task TracksMandatoryReturnOrNackBeforeNextConfirm(bool returned, PublishOutcome expected)
    {
        var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new Session(late.Task);
        await using var publisher = new RabbitPublisher(_ => Task.FromResult<IPublishSession>(session));
        var ct = TestContext.Current.CancellationToken;
        var first = publisher.PublishAsync(Message, ct);
        var second = publisher.PublishAsync(Message, ct);
        Assert.False(second.IsCompleted);
        late.SetException(new PublishException(1, returned));
        Assert.Equal(expected, await first);
        Assert.Equal(PublishOutcome.Confirmed, await second);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DiscardsUncertainSessionAndReconnects(bool timeout)
    {
        Exception error = timeout ? new OperationCanceledException() : new IOException();
        var broken = new Session(Task.FromException(error));
        var sessions = new Queue<IPublishSession>([broken, new Session(Task.CompletedTask)]);
        await using var publisher = new RabbitPublisher(_ => Task.FromResult(sessions.Dequeue()));
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(PublishOutcome.Unknown, await publisher.PublishAsync(Message, ct));
        Assert.True(broken.Disposed);
        Assert.Equal(PublishOutcome.Confirmed, await publisher.PublishAsync(Message, ct));
    }

    [Fact]
    public async Task ShutdownBeforeLateConfirmationCannotFinishTheClaim()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new Session(late.Task);
        await using var publisher = new RabbitPublisher(_ => Task.FromResult<IPublishSession>(session));
        var publish = publisher.PublishAsync(Message, stop.Token);
        await stop.CancelAsync();
        late.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publish);
        Assert.True(session.Disposed);
    }

    private sealed class Session(Task first) : IPublishSession
    {
        private int _sent;
        public bool Disposed { get; private set; }
        public Task SendAsync(Claim claim, CancellationToken ct) =>
            Interlocked.Increment(ref _sent) == 1 ? first : Task.CompletedTask;

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
