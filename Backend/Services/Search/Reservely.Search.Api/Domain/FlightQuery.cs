namespace Reservely.Search.Api.Domain;

public sealed record FlightQuery(
    string From, string To, DateOnly Date, int Passengers, int? Cabin,
    long? MinPriceMinor, long? MaxPriceMinor, string Sort, int Page, int PageSize);

public sealed record CityQuery(string Prefix, string Lang);
