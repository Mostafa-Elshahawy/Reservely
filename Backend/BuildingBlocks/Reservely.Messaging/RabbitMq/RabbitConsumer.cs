using System.Text;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Reservely.Messaging.RabbitMq;

public sealed class RabbitConsumer(BrokerOptions options, InboxConsumer consumer)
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

    public async Task SubscribeAsync(string queue, CancellationToken ct, Action? ready = null, Action? acknowledged = null,
        Action? failed = null)
    {
        await using var connection = await RabbitConnection.Factory(options).CreateConnectionAsync(ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
        await channel.BasicQosAsync(0, 8, global: false, ct);
        var subscription = new AsyncEventingBasicConsumer(channel);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        subscription.ShutdownAsync += (_, _) => { ended.TrySetResult(); return Task.CompletedTask; };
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
        var work = ready == null ? ct : drain.Token;
        subscription.ReceivedAsync += async (_, delivery) =>
        {
            if (ct.IsCancellationRequested || ended.Task.IsCompleted) return;
            await active.WaitAsync(CancellationToken.None);
            try { await HandleAsync(delivery); }
            finally { active.Release(); }
        };

        async Task HandleAsync(BasicDeliverEventArgs delivery)
        {
            if (ct.IsCancellationRequested || ended.Task.IsCompleted) return;
            var headers = Headers(delivery.BasicProperties);
            var decision = DeliveryDecision.RejectToDeadLetter;
            if (headers != null)
            {
                var message = new Delivery(queue, delivery.RoutingKey, delivery.Body.ToArray(), headers);
                decision = await consumer.HandleAsync(message, work);
            }
            else MessagingMetrics.Failures.Add(1);

            if (decision != DeliveryDecision.Ack || work.IsCancellationRequested) failed?.Invoke();
            if (work.IsCancellationRequested) return;
            if (decision == DeliveryDecision.Ack)
            {
                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, work);
                acknowledged?.Invoke();
            }
            else if (decision == DeliveryDecision.RejectToDeadLetter)
            {
                await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, work);
                MessagingMetrics.DeadLetters.Add(1);
            }
            else
                ended.TrySetResult();
        }
        await channel.BasicConsumeAsync(queue, autoAck: false, subscription, ct);
        ready?.Invoke();
        try { await ended.Task.WaitAsync(ct); }
        finally
        {
            ended.TrySetResult();
            drain.CancelAfter(TimeSpan.FromSeconds(20));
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
