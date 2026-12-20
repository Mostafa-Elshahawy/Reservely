namespace Reservely.Search.Api.Features.SearchFlights;

public sealed record CityHit(string Id, string City, string Country, string Label);

public sealed record CabinHit(int ClassType, int AvailableSeats, string UnitPrice);

public sealed record FlightHit(
    long FlightId, long Revision, string Airline, string FlightNumber,
    string DepartureAirport, string ArrivalAirport, DateTimeOffset DepartureUtc,
    DateTimeOffset ArrivalUtc, CabinHit[] Cabins);

public sealed record FlightPage(
    FlightHit[] Items, int Page, int PageSize, bool HasNext,
    DateTimeOffset ProjectionAsOfUtc, bool CacheDegraded);
