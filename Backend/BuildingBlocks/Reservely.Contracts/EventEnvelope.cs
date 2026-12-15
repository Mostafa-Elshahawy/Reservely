using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reservely.Contracts;

public sealed record EventEnvelope<T>(Guid MessageId, string EventType, int ContractVersion, string AggregateType,
    int AggregateId, long AggregateRevision, DateTime OccurredAtUtc, string CorrelationId, Guid CausationId,
    string? TraceParent, T Data);

public static class EventCodec
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.Strict,
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false
    };

    public static byte[] Encode<T>(EventEnvelope<T> message)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, Options);
        Decode(bytes);
        return bytes;
    }

    public static EventEnvelope<JsonElement> Decode(ReadOnlyMemory<byte> bytes)
    {
        var e = JsonSerializer.Deserialize<EventEnvelope<JsonElement>>(bytes.Span, Options)
            ?? throw new InvalidDataException("Empty event.");
        if (string.IsNullOrEmpty(e.EventType) || e.MessageId == Guid.Empty || e.CausationId == Guid.Empty ||
            e.AggregateId <= 0 || e.AggregateRevision <= 0 || e.OccurredAtUtc.Kind != DateTimeKind.Utc ||
            string.IsNullOrWhiteSpace(e.CorrelationId) || e.CorrelationId.Length > 128 ||
            e.CorrelationId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')) ||
            e.TraceParent != null && !ActivityContext.TryParse(e.TraceParent, null, out _) ||
            e.Data.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Invalid event metadata.");
        var flight = EventRoutes.For(e.EventType, e.ContractVersion).StartsWith("inventory.", StringComparison.Ordinal);
        if (e.AggregateType != (flight ? "flight" : "reservation") ||
            !e.Data.TryGetProperty(flight ? "id" : "reservationId", out var id) ||
            id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out var number) || number != e.AggregateId)
            throw new InvalidDataException("Event aggregate mismatch.");
        V1Validation.Check(e);
        return e;
    }

    public static IReadOnlyDictionary<string, string> Headers(ReadOnlyMemory<byte> bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        return doc.RootElement.EnumerateObject().Where(p => p.Name is
            "eventType" or "messageId" or "contractVersion" or "aggregateType" or "aggregateId" or
            "aggregateRevision" or "occurredAtUtc" or "correlationId" or "causationId" or "traceParent")
            .ToDictionary(p => p.Name, p => p.Value.ToString(), StringComparer.Ordinal);
    }
}
