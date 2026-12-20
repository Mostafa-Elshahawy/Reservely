using System.Security.Cryptography;
using System.Text.Json;
using Reservely.Contracts;

namespace Reservely.Notification.Worker.Domain;

public sealed record ReservationNotice(Guid MessageId, int ReservationId, long Revision,
    DateTime OccurredAtUtc, string Status, byte[] FactHash)
{
    public const string Queue = "notification.reservations.v1";

    public static ReservationNotice Parse(string queue, EventEnvelope<JsonElement> message)
    {
        if (queue != Queue || message is null || message.Data.ValueKind != JsonValueKind.Object ||
            message.EventType is not (nameof(ReservationConfirmedV1) or nameof(ReservationCancelledV1)))
            throw new InvalidDataException("Unsupported notification event.");

        try
        {
            // Encode also validates the envelope and the V1 status/revision pair.
            EventCodec.Encode(message);
            var data = message.Data;
            var fact = new
            {
                ReservationId = message.AggregateId,
                FlightId = data.GetProperty("flightId").GetInt32(),
                UserId = data.GetProperty("userId").GetString(),
                FlightNumber = data.GetProperty("flightNumber").GetString(),
                DepartureTimeUtc = data.GetProperty("departureTimeUtc").GetDateTime(),
                Status = data.GetProperty("status").GetString()!
            };
            return new(message.MessageId, message.AggregateId, message.AggregateRevision,
                message.OccurredAtUtc, fact.Status, SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(fact)));
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Malformed notification event.", error);
        }
    }
}
