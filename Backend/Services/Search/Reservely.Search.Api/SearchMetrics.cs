using System.Diagnostics.Metrics;

namespace Reservely.Search.Api;

internal static class SearchMetrics
{
    private static readonly Meter Meter = new("Reservely.Search");
    public static readonly Counter<long> Hits = Meter.CreateCounter<long>("cache.hits");
    public static readonly Counter<long> Misses = Meter.CreateCounter<long>("cache.misses");
    public static readonly Counter<long> Bypasses = Meter.CreateCounter<long>("cache.bypasses");
    public static readonly Counter<long> CacheFailures = Meter.CreateCounter<long>("cache.failures");
    public static readonly Counter<long> Unavailable = Meter.CreateCounter<long>("search.unavailable");
    public static readonly Counter<long> Retries = Meter.CreateCounter<long>("projection.retries");
    public static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("search.duration", "ms");
    public static readonly Histogram<double> Age = Meter.CreateHistogram<double>("projection.age", "s");
}
