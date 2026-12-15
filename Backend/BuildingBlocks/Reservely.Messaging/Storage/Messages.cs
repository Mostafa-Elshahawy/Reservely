using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Reservely.Contracts;

namespace Reservely.Messaging;

public sealed class OutboxMessage
{
    public Guid MessageId { get; init; }
    public required string EventType { get; init; }
    public required string AggregateType { get; init; }
    public int AggregateId { get; init; }
    public long AggregateRevision { get; init; }
    public required string Route { get; init; }
    public required byte[] Payload { get; init; }
    public DateTime OccurredAtUtc { get; init; }
    public DateTime NextAttemptUtc { get; set; }
    public int Attempts { get; set; }
    public Guid? LeaseToken { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
    public DateTime? PublishedUtc { get; set; }
    public string? LastError { get; set; }

    public static OutboxMessage Create(string eventType, int aggregateId, long revision,
        string correlationId, Guid causationId, object data)
    {
        var route = EventRoutes.For(eventType, 1);
        var aggregate = route.StartsWith("inventory.", StringComparison.Ordinal) ? "flight" : "reservation";
        var now = DateTime.UtcNow;
        var id = Guid.NewGuid();
        var trace = Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.Id : null;
        var envelope = new EventEnvelope<object>(id, eventType, 1, aggregate, aggregateId, revision,
            now, correlationId, causationId, trace, data);
        return new OutboxMessage
        {
            MessageId = id, EventType = eventType, AggregateType = aggregate, AggregateId = aggregateId,
            AggregateRevision = revision, OccurredAtUtc = now, NextAttemptUtc = now,
            Route = route, Payload = EventCodec.Encode(envelope)
        };
    }
}

public sealed class InboxMessage
{
    public required string ConsumerName { get; init; }
    public Guid MessageId { get; init; }
    public required byte[] PayloadHash { get; init; }
    public DateTime ProcessedUtc { get; init; }
}

public static class MessageMapping
{
    public static void AddJournals(this ModelBuilder model, string owner, string schema)
    {
        var outgoing = model.Entity<OutboxMessage>();
        outgoing.ToTable(owner + "OutboxMessages", schema);
        outgoing.HasKey(x => x.MessageId);
        outgoing.Property(x => x.MessageId).ValueGeneratedNever();
        outgoing.Property(x => x.EventType).HasMaxLength(100);
        outgoing.Property(x => x.AggregateType).HasMaxLength(40);
        outgoing.Property(x => x.Route).HasMaxLength(150);
        outgoing.Property(x => x.LastError).HasMaxLength(256);
        outgoing.HasIndex(x => new { x.AggregateType, x.AggregateId, x.AggregateRevision, x.EventType }).IsUnique();
        outgoing.HasIndex(x => new { x.NextAttemptUtc, x.MessageId }).HasFilter("[PublishedUtc] IS NULL");
        var incoming = model.Entity<InboxMessage>();
        incoming.ToTable(owner + "InboxMessages", schema);
        incoming.HasKey(x => new { x.ConsumerName, x.MessageId });
        incoming.Property(x => x.ConsumerName).HasMaxLength(150);
        incoming.Property(x => x.PayloadHash).HasMaxLength(32);
    }
}
