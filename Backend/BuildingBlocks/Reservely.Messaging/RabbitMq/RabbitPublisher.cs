using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Reservely.Contracts;

namespace Reservely.Messaging.RabbitMq;

internal interface IPublishSession : IAsyncDisposable
{
    Task SendAsync(Claim claim, CancellationToken ct);
}

public sealed class RabbitPublisher : IEventTransport, IAsyncDisposable
{
    private readonly Func<CancellationToken, Task<IPublishSession>> _open;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IPublishSession? _session;
    private int _failures;
    private bool _disposed;

    public RabbitPublisher(BrokerOptions options) : this(ct => RabbitConnection.OpenAsync(options, ct)) { }

    internal RabbitPublisher(Func<CancellationToken, Task<IPublishSession>> open) => _open = open;

    public async Task<PublishOutcome> PublishAsync(Claim claim, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_failures > 0)
                await Task.Delay(Random.Shared.Next(100, 100 << _failures), ct);
            _session ??= await _open(ct);
            await _session.SendAsync(claim, ct);
            ct.ThrowIfCancellationRequested();
            _failures = 0;
            return PublishOutcome.Confirmed;
        }
        catch (PublishException ex)
        {
            _failures = 0;
            return ex.IsReturn ? PublishOutcome.Returned : PublishOutcome.Nacked;
        }
        catch (Exception) when (!_disposed)
        {
            _failures = Math.Min(_failures + 1, 4);
            await DiscardAsync();
            ct.ThrowIfCancellationRequested();
            return PublishOutcome.Unknown;
        }
        finally { _gate.Release(); }
    }

    internal static BasicProperties Properties(Claim claim)
    {
        var message = EventCodec.Decode(claim.Payload);
        if (message.MessageId != claim.MessageId ||
            EventRoutes.For(message.EventType, message.ContractVersion) != claim.Route)
            throw new InvalidDataException("Outbox identity or route mismatch.");

        return new BasicProperties
        {
            Persistent = true,
            ContentType = "application/json",
            MessageId = message.MessageId.ToString(),
            Type = message.EventType,
            CorrelationId = message.CorrelationId,
            Headers = EventCodec.Headers(claim.Payload).ToDictionary(h => h.Key, h => (object?)h.Value)
        };
    }

    private async ValueTask DiscardAsync()
    {
        var previous = _session;
        _session = null;
        if (previous != null)
            await previous.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _disposed = true;
            await DiscardAsync();
        }
        finally { _gate.Release(); }
    }
}
