using System.Collections.Frozen;

namespace Reservely.Contracts;

public static class EventRoutes
{
    public static IReadOnlyDictionary<string, string> All { get; } = new Dictionary<string, string>
    {
        [nameof(FlightPublishedV1)] = "inventory.flight.published.v1",
        [nameof(FlightUpdatedV1)] = "inventory.flight.updated.v1",
        [nameof(FlightStatusChangedV1)] = "inventory.flight.status-changed.v1",
        [nameof(InventoryChangedV1)] = "inventory.seats.changed.v1",
        [nameof(ReservationConfirmedV1)] = "reservation.booking.confirmed.v1",
        [nameof(ReservationCancelledV1)] = "reservation.booking.cancelled.v1"
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static string For(string eventType, int version) =>
        version == 1 && All.TryGetValue(eventType, out var route)
            ? route : throw new InvalidDataException("Unsupported event contract.");
}
