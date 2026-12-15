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

    private async Task SubscribeAsync(string queue, CancellationToken ct)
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
            MessagingMetrics.Failures.Add(1);
            ended.TrySetResult();
            return Task.CompletedTask;
        };
        subscription.ReceivedAsync += async (_, delivery) =>
        {
            if (ct.IsCancellationRequested || ended.Task.IsCompleted) return;
            var headers = Headers(delivery.BasicProperties);
            var decision = DeliveryDecision.RejectToDeadLetter;
            if (headers != null)
            {
                var message = new Delivery(queue, delivery.RoutingKey, delivery.Body.ToArray(), headers);
                decision = await consumer.HandleAsync(message, ct);
            }
            else MessagingMetrics.Failures.Add(1);

            if (ct.IsCancellationRequested) return;
            if (decision == DeliveryDecision.Ack)
                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, ct);
            else if (decision == DeliveryDecision.RejectToDeadLetter)
                await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, ct);
            else
                ended.TrySetResult();
        };
        await channel.BasicConsumeAsync(queue, autoAck: false, subscription, ct);
        await ended.Task.WaitAsync(ct);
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
