using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Reservely.Contracts;

namespace Reservely.Messaging;

public interface IEventHandler<TContext> where TContext : DbContext
{
    Task HandleAsync(TContext db, EventEnvelope<JsonElement> message, CancellationToken ct);
}

public interface IInboxTransaction
{
    Task<InboxResult> ApplyOnceAsync(string consumer, EventEnvelope<JsonElement> message,
        ReadOnlyMemory<byte> hash, CancellationToken ct);
}

public sealed class InboxTransaction<TContext>(TContext db, IEventHandler<TContext> handler, TimeProvider clock)
    : IInboxTransaction where TContext : DbContext
{
    public async Task<InboxResult> ApplyOnceAsync(string consumer, EventEnvelope<JsonElement> message,
        ReadOnlyMemory<byte> hash, CancellationToken ct)
    {
        var rows = db.Set<InboxMessage>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize only this subscription and ID. A competing transaction reads the
        // committed marker, never a half-applied effect. SQLite begins an immediate write transaction.
        if (db.Database.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer")
        {
            var resource = $"inbox:{consumer}:{message.MessageId:N}";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @rc int;
                EXEC @rc = sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive',
                    @LockOwner='Transaction', @LockTimeout=5000;
                IF @rc < 0 THROW 51000, 'Inbox serialization timeout', 1;
                """, ct);
        }
        var original = await rows.AsNoTracking().SingleOrDefaultAsync(
            row => row.ConsumerName == consumer && row.MessageId == message.MessageId, ct);
        if (original != null)
            return hash.Span.SequenceEqual(original.PayloadHash) ? InboxResult.Duplicate : InboxResult.Conflict;

        rows.Add(new InboxMessage { ConsumerName = consumer, MessageId = message.MessageId,
            PayloadHash = hash.ToArray(), ProcessedUtc = clock.GetUtcNow().UtcDateTime });
        await db.SaveChangesAsync(ct);
        await handler.HandleAsync(db, message, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return InboxResult.Applied;
    }
}
