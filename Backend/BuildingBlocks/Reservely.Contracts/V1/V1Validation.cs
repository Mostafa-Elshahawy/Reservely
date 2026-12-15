using System.Text.Json;

namespace Reservely.Contracts;

internal static class V1Validation
{
    private static bool Text(JsonElement value, string name) =>
        value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(field.GetString());

    private static bool Utc(JsonElement value, string name, out DateTime time)
    {
        time = default;
        return Text(value, name) && value.GetProperty(name).TryGetDateTime(out time) &&
            time.Kind == DateTimeKind.Utc && time != default;
    }

    private static bool Number(JsonElement value, string name, out int result)
    {
        result = -1;
        return value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.Number &&
            field.TryGetInt32(out result);
    }

    public static void Check(EventEnvelope<JsonElement> e)
    {
        var d = e.Data;
        if (Sensitive(d)) throw new InvalidDataException("Sensitive event field.");
        if (e.AggregateType == "reservation")
        {
            var confirmed = e.EventType == nameof(ReservationConfirmedV1);
            if (e.AggregateRevision != (confirmed ? 1 : 2) ||
                !Number(d, "flightId", out var id) || id <= 0 || !Text(d, "userId") || !Text(d, "flightNumber") ||
                !Utc(d, "departureTimeUtc", out _) || !Text(d, "status") ||
                d.GetProperty("status").GetString() != (confirmed ? "confirmed" : "cancelled"))
                throw new InvalidDataException("Invalid reservation event.");
            return;
        }

        if (!d.TryGetProperty("revision", out var rev) || rev.ValueKind != JsonValueKind.Number ||
            !rev.TryGetInt64(out var revision) || revision != e.AggregateRevision ||
            !d.TryGetProperty("isDeleted", out var deleted) || deleted.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("Invalid flight revision.");
        if (deleted.GetBoolean())
        {
            if (e.EventType is not (nameof(FlightUpdatedV1) or nameof(InventoryChangedV1)) ||
                d.EnumerateObject().Count() != 3) throw new InvalidDataException("Invalid flight tombstone.");
            return;
        }

        string[] fields = ["airline", "flightNumber", "duration", "status", "departureAirport", "arrivalAirport",
            "departureCity", "arrivalCity", "departureCountry", "arrivalCountry"];
        if (fields.Any(f => !Text(d, f)) || !Utc(d, "departureTime", out var departure) ||
            !Utc(d, "arrivalTime", out var arrival) || arrival <= departure || !Utc(d, "createdAt", out _) ||
            !Number(d, "departureLounge", out _) || !Number(d, "arrivalLounge", out _) ||
            !d.TryGetProperty("flightClasses", out var cabins) || cabins.ValueKind != JsonValueKind.Array ||
            cabins.GetArrayLength() is < 1 or > 3)
            throw new InvalidDataException("Incomplete flight snapshot.");

        int last = -1;
        foreach (var c in cabins.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object || !Number(c, "classType", out var code) || code <= last || code > 2 ||
                !Number(c, "totalSeats", out var total) || !Number(c, "availableSeats", out var available) ||
                available < 0 || available > total || !c.TryGetProperty("price", out var price) ||
                price.ValueKind != JsonValueKind.Number || !price.TryGetDecimal(out var fare) || fare < 0 ||
                decimal.Round(fare, 2) != fare) throw new InvalidDataException("Invalid cabin snapshot.");
            last = code;
        }
    }

    private static bool Sensitive(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().Any(p => p.Name.ToLowerInvariant() is
            "authorization" or "token" or "password" or "jwt" or "email" or "passengername" or "idempotencykey"
            or "idempotency-key" or "x-inventory-key" || Sensitive(p.Value)),
        JsonValueKind.Array => element.EnumerateArray().Any(Sensitive),
        _ => false
    };
}
