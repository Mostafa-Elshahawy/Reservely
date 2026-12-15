namespace Reservely.Contracts;

public sealed record FlightPublishedV1;
public sealed record FlightUpdatedV1;
public sealed record FlightStatusChangedV1;
public sealed record InventoryChangedV1;

public sealed record ReservationConfirmedV1(int ReservationId, int FlightId, string UserId,
    string FlightNumber, DateTime DepartureTimeUtc, string Status);
public sealed record ReservationCancelledV1(int ReservationId, int FlightId, string UserId,
    string FlightNumber, DateTime DepartureTimeUtc, string Status);
