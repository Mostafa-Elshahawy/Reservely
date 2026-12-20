using System.Diagnostics.Metrics;

namespace Reservely.Notification.Worker;

internal static class NotificationMetrics
{
    private static readonly Meter Meter = new("Reservely.Notification");
    private static readonly Counter<long> Events = Meter.CreateCounter<long>("notification.events");
    internal static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("notification.processing.duration", "s");

    internal static void Count(string outcome) => Events.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
}
