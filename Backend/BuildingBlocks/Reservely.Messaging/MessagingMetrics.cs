using System.Diagnostics.Metrics;

namespace Reservely.Messaging;

internal static class MessagingMetrics
{
    private static readonly Meter Meter = new("Reservely.Messaging");
    public static readonly Counter<long> Attempts = Meter.CreateCounter<long>("outbox.attempts");
    public static readonly Counter<long> Returns = Meter.CreateCounter<long>("outbox.returned");
    public static readonly Counter<long> Stale = Meter.CreateCounter<long>("outbox.stale");
    public static readonly Histogram<double> Latency = Meter.CreateHistogram<double>("outbox.confirm.duration", "s");
    public static readonly Counter<long> Duplicates = Meter.CreateCounter<long>("inbox.duplicates");
    public static readonly Counter<long> DeadLetters = Meter.CreateCounter<long>("inbox.dead_letters");
    public static readonly Counter<long> Acknowledged = Meter.CreateCounter<long>("inbox.acknowledged");
    public static readonly Counter<long> SettlementFailures = Meter.CreateCounter<long>("inbox.settlement.failures");
    public static readonly Counter<long> Failures = Meter.CreateCounter<long>("inbox.failures");
    private static readonly Gauge<long> Pending = Meter.CreateGauge<long>("outbox.pending");
    private static readonly Gauge<double> Age = Meter.CreateGauge<double>("outbox.oldest.age", "s");

    private static readonly Gauge<double> DueAge = Meter.CreateGauge<double>("outbox.due.oldest.age", "s");

    public static void Backlog(long count, TimeSpan oldest, TimeSpan oldestDue)
    {
        Pending.Record(count);
        Age.Record(Math.Max(0, oldest.TotalSeconds));
        DueAge.Record(Math.Max(0, oldestDue.TotalSeconds));
    }
}
