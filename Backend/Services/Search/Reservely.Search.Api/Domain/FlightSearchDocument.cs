using System.Text;
using Reservely.Contracts;

namespace Reservely.Search.Api.Domain;

public sealed record ProjectionHead(string Index, DateTimeOffset ProjectionAsOfUtc);

public sealed record ProjectionControl(DateTimeOffset ProjectionAsOfUtc)
{
    public string Kind => "control";
}

public sealed record RouteDate(string From, string To, DateOnly Date);

public sealed record IndexedCabin(int ClassType, int AvailableSeats, long PriceMinor)
{
    public static IndexedCabin From(FlightCabinV1 cabin)
    {
        var minor = checked(cabin.Price * 100m);
        if (minor != decimal.Truncate(minor) || minor < 0) throw new InvalidDataException("Invalid fare.");
        return new(cabin.ClassType, cabin.AvailableSeats, checked((long)minor));
    }
}

public sealed record IndexedPlace(string Id, string City, string Country, string ArabicCity,
    string ArabicCountry, string[] Prefixes, string SortEn, string SortAr)
{
    public static IndexedPlace From(Place place)
    {
        var prefixes = PrefixesOf(place.City).Union(PrefixesOf(place.ArabicCity)).ToArray();
        string Key(string lang) => Place.Normalize(place.Localize(lang).Label) + "\0" + place.Id;
        return new(place.Id, place.City, place.Country, place.ArabicCity, place.ArabicCountry,
            prefixes, Key("en"), Key("ar"));
    }

    private static IEnumerable<string> PrefixesOf(string city)
    {
        var prefix = new StringBuilder();
        int length = 0;
        foreach (var rune in Place.Normalize(city).EnumerateRunes().Take(64))
        {
            prefix.Append(rune);
            if (++length >= 2) yield return prefix.ToString();
        }
    }
}

public sealed record FlightSearchDocument(long Id, long Revision, bool IsDeleted, string SnapshotHash,
    DateTimeOffset AppliedAtUtc, RouteDate? PreviousRoute = null)
{
    public string Kind => IsDeleted ? "tombstone" : "flight";
    public RouteDate? Route { get; init; }
    public string? Status { get; init; }
    public string? Airline { get; init; }
    public string? FlightNumber { get; init; }
    public string? DepartureAirport { get; init; }
    public string? ArrivalAirport { get; init; }
    public DateTimeOffset? DepartureUtc { get; init; }
    public long? DepartureUtcTicks => DepartureUtc?.UtcTicks;
    public DateTimeOffset? ArrivalUtc { get; init; }
    public IndexedCabin[]? Cabins { get; init; }
    public IndexedPlace[]? Places { get; init; }

    public static FlightSearchDocument From(FlightSnapshotV1 snapshot, string hash,
        RouteDate? previous, DateTimeOffset appliedAtUtc)
    {
        var document = new FlightSearchDocument(snapshot.Id, snapshot.Revision, snapshot.IsDeleted,
            hash, appliedAtUtc.ToUniversalTime(), previous);
        if (snapshot is FlightTombstoneV1) return document;

        var flight = (FlightDocumentV1)snapshot;
        var origin = Place.From(flight.DepartureCountry, flight.DepartureCity);
        var destination = Place.From(flight.ArrivalCountry, flight.ArrivalCity);
        return document with
        {
            Route = new(origin.Id, destination.Id, DateOnly.FromDateTime(flight.DepartureTime)),
            Airline = flight.Airline,
            FlightNumber = flight.FlightNumber,
            Status = flight.Status,
            DepartureAirport = flight.DepartureAirport,
            ArrivalAirport = flight.ArrivalAirport,
            DepartureUtc = DateTime.SpecifyKind(flight.DepartureTime, DateTimeKind.Utc),
            ArrivalUtc = DateTime.SpecifyKind(flight.ArrivalTime, DateTimeKind.Utc),
            Cabins = flight.FlightClasses.Select(IndexedCabin.From).ToArray(),
            Places = [IndexedPlace.From(origin), IndexedPlace.From(destination)]
        };
    }
}
