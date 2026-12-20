using Reservely.Search.Api.Domain;

namespace Reservely.Search.Api.Features.SearchFlights;

internal static class FlightQueryBuilder
{
    internal static List<object> Scheduled() =>
    [
        new { term = new { kind = "flight" } },
        new { term = new { isDeleted = false } },
        new { term = new { status = "Scheduled" } }
    ];

    public static object Build(FlightQuery q, DateTimeOffset now)
    {
        var start = q.Date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).Ticks;
        var end = start + TimeSpan.TicksPerDay;
        List<object> cabins =
        [
            new { range = new Dictionary<string, object> { ["cabins.availableSeats"] = new { gte = q.Passengers } } }
        ];
        if (q.Cabin.HasValue)
            cabins.Add(new { term = new Dictionary<string, int> { ["cabins.classType"] = q.Cabin.Value } });
        if (q.MinPriceMinor.HasValue || q.MaxPriceMinor.HasValue)
            cabins.Add(new { range = new Dictionary<string, object>
            {
                ["cabins.priceMinor"] = new { gte = q.MinPriceMinor, lte = q.MaxPriceMinor }
            } });

        var eligible = new { @bool = new { filter = cabins } };
        var filter = Scheduled();
        filter.Add(new { term = new Dictionary<string, string> { ["route.from"] = q.From } });
        filter.Add(new { term = new Dictionary<string, string> { ["route.to"] = q.To } });
        filter.Add(new { range = new { departureUtcTicks = new { gte = start, lt = end } } });
        filter.Add(new { range = new { departureUtcTicks = new { gt = now.UtcTicks + 4 * TimeSpan.TicksPerHour } } });
        filter.Add(new { nested = new { path = "cabins", query = eligible,
            inner_hits = new { name = "cabins", size = 3, sort = new[] { "cabins.classType" } } } });

        List<object> sort = [];
        if (q.Sort != "departure")
            sort.Add(new Dictionary<string, object>
            {
                ["cabins.priceMinor"] = new
                {
                    order = q.Sort == "priceDesc" ? "desc" : "asc", mode = "min",
                    nested = new { path = "cabins", filter = eligible }
                }
            });
        sort.Add(new { departureUtcTicks = "asc" });
        sort.Add(new { id = "asc" });
        var offset = (q.Page - 1) * q.PageSize;
        return new
        {
            from = offset, size = Math.Min(q.PageSize + 1, 1000 - offset), track_total_hits = false,
            _source = new[] { "id", "revision", "airline", "flightNumber", "departureAirport",
                "arrivalAirport", "departureUtc", "arrivalUtc" },
            query = new { @bool = new { filter } }, sort
        };
    }
}
