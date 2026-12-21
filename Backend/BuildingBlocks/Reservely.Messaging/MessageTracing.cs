using System.Diagnostics;
using System.Text.Json;
using Reservely.Contracts;

namespace Reservely.Messaging;

internal static class MessageTracing
{
    private static readonly ActivitySource Source = new("Reservely.Messaging");

    // Both operations use the original parent. Rewriting the envelope for a publish
    // attempt would change the inbox hash and break deduplication on redelivery.
    public static Activity? StartPublish(Claim claim)
    {
        if (!Source.HasListeners()) return null;
        try
        {
            return Start("send", ActivityKind.Producer, EventCodec.Decode(claim.Payload).TraceParent);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            // The transport owns validation and its failure policy.
            return null;
        }
    }

    public static Activity? StartProcessing(string? traceParent) =>
        Start("process", ActivityKind.Consumer, traceParent);

    public static Activity? StartSettlement(ActivityContext processing) =>
        processing == default ? null : Start("settle", ActivityKind.Client, processing);

    private static Activity? Start(string operation, ActivityKind kind, string? traceParent)
    {
        ActivityContext.TryParse(traceParent, null, isRemote: true, out var parent);
        return Start(operation, kind, parent);
    }

    private static Activity? Start(string operation, ActivityKind kind, ActivityContext parent)
    {
        var span = Source.StartActivity($"rabbitmq {operation}", kind, parent);
        span?.SetTag("messaging.system", "rabbitmq");
        span?.SetTag("messaging.operation.type", operation);
        return span;
    }
}
