using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using Reservely.Search.Api.Features.SearchFlights;

namespace Reservely.Search.Api.Domain;

public sealed record Place(string Id, string Country, string City, string ArabicCountry, string ArabicCity)
{
    private sealed record Alias(string Country, string City, string ArabicCountry, string ArabicCity);

    private static readonly Alias[] Aliases =
    [
        new("Egypt", "Cairo", "مصر", "القاهرة"),
        new("UK", "London", "المملكة المتحدة", "لندن"),
        new("France", "Paris", "فرنسا", "باريس"),
        new("UAE", "Dubai", "الإمارات العربية المتحدة", "دبي"),
        new("USA", "New York", "الولايات المتحدة", "نيويورك"),
        new("Saudi Arabia", "Jeddah", "السعودية", "جدة")
    ];

    private static readonly JsonSerializerOptions CanonicalJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Normalize(string value) =>
        string.Join(' ', value.Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .ToUpperInvariant();

    public static Place From(string country, string city)
    {
        var countryKey = Normalize(country);
        var cityKey = Normalize(city);
        var alias = Aliases.FirstOrDefault(a =>
            (Normalize(a.Country) == countryKey || a.ArabicCountry == countryKey) &&
            (Normalize(a.City) == cityKey || a.ArabicCity == cityKey));
        if (alias is not null)
        {
            country = alias.Country;
            city = alias.City;
            countryKey = Normalize(country);
            cityKey = Normalize(city);
        }

        var pair = JsonSerializer.SerializeToUtf8Bytes(new[] { countryKey, cityKey }, CanonicalJson);
        var id = Base64Url.EncodeToString(SHA256.HashData(pair));
        return new(id, country, city, alias?.ArabicCountry ?? country, alias?.ArabicCity ?? city);
    }

    public CityHit Localize(string lang) => lang == "ar"
        ? new(Id, ArabicCity, ArabicCountry, $"{ArabicCity}، {ArabicCountry}")
        : new(Id, City, Country, $"{City}, {Country}");
}
