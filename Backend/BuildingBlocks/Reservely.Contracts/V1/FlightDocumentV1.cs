using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Reservely.Contracts;

public sealed record FlightCabinV1(int ClassType, int TotalSeats, int AvailableSeats, decimal Price);

public abstract record FlightSnapshotV1(int Id, long Revision, bool IsDeleted);

public sealed record FlightTombstoneV1(int Id, long Revision) : FlightSnapshotV1(Id, Revision, true);

public sealed record FlightDocumentV1(
    int Id, long Revision, string Airline, string FlightNumber, string Status, string Duration,
    int DepartureLounge, int ArrivalLounge, DateTime DepartureTime, DateTime ArrivalTime,
    string DepartureAirport, string ArrivalAirport, string DepartureCity, string DepartureCountry,
    string ArrivalCity, string ArrivalCountry, DateTime CreatedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTime? UpdatedAt,
    ImmutableArray<FlightCabinV1> FlightClasses) : FlightSnapshotV1(Id, Revision, false);
