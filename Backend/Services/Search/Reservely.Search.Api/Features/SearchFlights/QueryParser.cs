using System.Buffers.Text;
using System.Globalization;
using System.Text.RegularExpressions;
using Reservely.Search.Api.Domain;

namespace Reservely.Search.Api.Features.SearchFlights;

public sealed record QueryResult<T>(T? Value, Dictionary<string, string[]> Errors);

public static partial class QueryParser
{
    public static QueryResult<FlightQuery> Flights(IQueryCollection query, DateTimeOffset now)
    {
        var errors = ValidateKeys(query, "from", "to", "date", "passengers", "cabin",
            "minPrice", "maxPrice", "sort", "page", "pageSize");
        if (errors.Count > 0) return new(null, errors);

        var from = query["from"].ToString();
        var to = query["to"].ToString();
        if (!ValidId(from)) errors["from"] = ["invalid"];
        if (!ValidId(to)) errors["to"] = ["invalid"];
        else if (to == from) errors["to"] = ["samePlace"];

        if (!DateOnly.TryParseExact(query["date"].ToString(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date) || date < DateOnly.FromDateTime(now.UtcDateTime))
            errors["date"] = ["invalid"];

        int Number(string field, int min, int max, int? fallback = null)
        {
            if (!query.ContainsKey(field) && fallback.HasValue) return fallback.Value;
            var text = query[field].ToString();
            if (text.Length > 0 && text.All(char.IsAsciiDigit) &&
                int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) &&
                value >= min && value <= max)
                return value;

            errors[field] = ["invalid"];
            return 0;
        }

        var passengers = Number("passengers", 1, 9);
        int? cabin = query.ContainsKey("cabin") ? Number("cabin", 0, 2) : null;
        var page = Number("page", 1, 1000, 1);
        var pageSize = Number("pageSize", 1, 50, 20);
        if (checked((long)page * pageSize) > 1000) errors["page"] = ["windowExceeded"];

        var sort = query.ContainsKey("sort") ? query["sort"].ToString() : "departure";
        if (sort is not ("departure" or "priceAsc" or "priceDesc")) errors["sort"] = ["invalid"];

        long? Price(string field)
        {
            if (!query.ContainsKey(field)) return null;
            var text = query[field].ToString();
            if (PricePattern().IsMatch(text) &&
                decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var price) &&
                price <= 9999999999999999.99m)
                return checked((long)(price * 100m));

            errors[field] = ["invalid"];
            return null;
        }

        var min = Price("minPrice");
        var max = Price("maxPrice");
        if (min > max) errors["maxPrice"] = ["belowMinimum"];
        return new(errors.Count == 0
            ? new(from, to, date, passengers, cabin, min, max, sort, page, pageSize)
            : null, errors);
    }

    public static QueryResult<CityQuery> Cities(IQueryCollection query)
    {
        var errors = ValidateKeys(query, "q", "lang");
        if (errors.Count > 0) return new(null, errors);

        var prefix = Place.Normalize(query["q"].ToString());
        var lang = query.ContainsKey("lang") ? query["lang"].ToString() : "en";
        if (prefix.EnumerateRunes().Count() is < 2 or > 64) errors["q"] = ["invalid"];
        if (lang is not ("en" or "ar")) errors["lang"] = ["invalid"];
        return new(errors.Count == 0 ? new(prefix, lang) : null, errors);
    }

    private static Dictionary<string, string[]> ValidateKeys(IQueryCollection query, params string[] allowed)
    {
        Dictionary<string, string[]> errors = [];
        foreach (var (key, values) in query)
        {
            if (!allowed.Contains(key, StringComparer.Ordinal)) errors[key] = ["unsupported"];
            else if (values.Count != 1) errors[key] = ["duplicate"];
        }
        return errors;
    }

    private static bool ValidId(string text)
    {
        Span<byte> bytes = stackalloc byte[32];
        return text.Length == 43 && Base64Url.IsValid(text) && Base64Url.TryDecodeFromChars(text, bytes, out var count)
            && count == 32 && Base64Url.EncodeToString(bytes) == text;
    }

    [GeneratedRegex(@"\A[0-9]+(?:\.[0-9]{1,2})?\z")]
    private static partial Regex PricePattern();
}
