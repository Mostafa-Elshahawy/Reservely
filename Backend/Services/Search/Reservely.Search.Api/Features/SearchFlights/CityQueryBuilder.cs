using Reservely.Search.Api.Domain;

namespace Reservely.Search.Api.Features.SearchFlights;

internal static class CityQueryBuilder
{
    public static object Build(CityQuery q)
    {
        var prefix = new { term = new Dictionary<string, string> { ["places.prefixes"] = q.Prefix } };
        var filter = FlightQueryBuilder.Scheduled();
        filter.Add(new { nested = new { path = "places", query = prefix } });
        var cities = new
        {
            terms = new
            {
                field = q.Lang == "ar" ? "places.sortAr" : "places.sortEn",
                size = 8, order = new { _key = "asc" }
            },
            aggs = new { label = new { top_hits = new { size = 1,
                _source = new[] { "places.id", "places.city", "places.country", "places.arabicCity", "places.arabicCountry" }
            } } }
        };
        var matching = new { filter = prefix, aggs = new { cities } };
        var places = new { nested = new { path = "places" }, aggs = new { matching } };
        return new
        {
            size = 0, track_total_hits = false,
            query = new { @bool = new { filter } }, aggs = new { places }
        };
    }
}
