using System.Text;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Reservely.Messaging.RabbitMq;

public interface ISerialSubscription
{
    Task SubscribeAsync(string queue, ushort prefetch, Action acknowledged, Action rejected, CancellationToken ct);
}

public sealed class RabbitConsumer(BrokerOptions options, InboxConsumer consumer) : ISerialSubscription
{
    public async Task RunAsync(string queue, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { await SubscribeAsync(queue, ct); }
                catch (Exception ex) when (ex is IOException or BrokerUnreachableException or OperationInterruptedException)
                {
                    MessagingMetrics.Failures.Add(1);
                }
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    public static async Task<(uint Ready, uint Consumers)> InspectAsync(BrokerOptions credentials,
        string queue, CancellationToken ct)
    {
        await using var connection = await RabbitConnection.Factory(credentials).CreateConnectionAsync(ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
        var state = await channel.QueueDeclarePassiveAsync(queue, ct);
        return (state.MessageCount, state.ConsumerCount);
    }

    internal static ushort ResolvePrefetch(bool drainOnCancel, ushort? prefetch) =>
        prefetch ?? (drainOnCancel ? (ushort)1 : (ushort)8);

    public Task SubscribeAsync(string queue, CancellationToken ct, Action? ready = null, Action? acknowledged = null,
        Action? failed = null, bool drainOnCancel = false, ushort? prefetch = null) =>
        SubscribeCoreAsync(queue, ct, ready, acknowledged, failed, drainOnCancel, prefetch, null);

    Task ISerialSubscription.SubscribeAsync(string queue, ushort prefetch, Action acknowledged, Action rejected,
        CancellationToken ct) =>
        SubscribeCoreAsync(queue, ct, null, acknowledged, null, false, prefetch, rejected);

    private async Task SubscribeCoreAsync(string queue, CancellationToken ct, Action? ready, Action? acknowledged,
        Action? failed, bool drainOnCancel, ushort? prefetch, Action? rejected)
    {
        await using var connection = await RabbitConnection.Factory(options).CreateConnectionAsync(ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
        await channel.BasicQosAsync(0, ResolvePrefetch(drainOnCancel, prefetch), global: false, ct);
        var subscription = new AsyncEventingBasicConsumer(channel);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        subscription.ShutdownAsync += (_, _) =>
        {
            if (drainOnCancel && !ended.Task.IsCompleted) failed?.Invoke();
            ended.TrySetResult();
            return Task.CompletedTask;
        };
        subscription.UnregisteredAsync += (_, _) => { ended.TrySetResult(); return Task.CompletedTask; };
        channel.CallbackExceptionAsync += (_, _) =>
        {
            failed?.Invoke();
            MessagingMetrics.Failures.Add(1);
            ended.TrySetResult();
            return Task.CompletedTask;
        };
        using var active = new SemaphoreSlim(1);
        using var drain = new CancellationTokenSource();
        var work = ready == null && !drainOnCancel ? ct : drain.Token;
        bool Stopped() => (drainOnCancel ? work : ct).IsCancellationRequested || ended.Task.IsCompleted;
        subscription.ReceivedAsync += async (_, delivery) =>
        {
            if (Stopped()) return;
            await active.WaitAsync(CancellationToken.None);
            try { await HandleAsync(delivery); }
            finally { active.Release(); }
        };

        async Task HandleAsync(BasicDeliverEventArgs delivery)
        {
            if (Stopped()) return;
            var headers = Headers(delivery.BasicProperties);
            var result = new InboxDecision(DeliveryDecision.RejectToDeadLetter);
            if (headers != null)
            {
                var message = new Delivery(queue, delivery.RoutingKey, delivery.Body.ToArray(), headers);
                result = await consumer.HandleForSettlementAsync(message, work);
            }
            else MessagingMetrics.Failures.Add(1);

            var decision = result.Decision;
            if (decision != DeliveryDecision.Ack || work.IsCancellationRequested) failed?.Invoke();
            if (work.IsCancellationRequested) return;
            if (decision == DeliveryDecision.Ack)
            {
                await result.SettleAsync(() => channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, work));
                acknowledged?.Invoke();
            }
            else if (decision == DeliveryDecision.RejectToDeadLetter)
            {
                await result.SettleAsync(() => channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, work));
                rejected?.Invoke();
            }
            else
                ended.TrySetResult();
        }
        var tag = await channel.BasicConsumeAsync(queue, autoAck: false, subscription, ct);
        ready?.Invoke();
        try { await ended.Task.WaitAsync(ct); }
        catch (OperationCanceledException) when (drainOnCancel && ct.IsCancellationRequested)
        {
            // Passive queue counts exclude deliveries already buffered by the client.
            // The serial dispatcher raises UnregisteredAsync after those callbacks.
            drain.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                await channel.BasicCancelAsync(tag, cancellationToken: drain.Token);
                await ended.Task.WaitAsync(drain.Token);
            }
            catch (OperationCanceledException ex)
            {
                throw new IOException("Could not confirm consumer drain.", ex);
            }
        }
        finally
        {
            ended.TrySetResult();
            if (!drain.IsCancellationRequested) drain.CancelAfter(TimeSpan.FromSeconds(20));
            await active.WaitAsync(CancellationToken.None);
            active.Release();
        }
    }

    internal static Dictionary<string, string>? Headers(IReadOnlyBasicProperties properties)
    {
        if (properties.ContentType != "application/json" || properties.Headers == null)
            return null;

        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in properties.Headers)
        {
            if (key.StartsWith("x-", StringComparison.Ordinal)) continue;
            if (value is byte[] bytes) headers[key] = Encoding.UTF8.GetString(bytes);
            else if (value is string text) headers[key] = text;
            else return null;
        }
        return headers.TryGetValue("messageId", out var id) && id == properties.MessageId &&
               headers.TryGetValue("correlationId", out var correlation) && correlation == properties.CorrelationId &&
               headers.TryGetValue("eventType", out var type) && type == properties.Type ? headers : null;
    }
}
