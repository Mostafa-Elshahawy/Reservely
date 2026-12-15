using Microsoft.EntityFrameworkCore;

namespace Reservely.Messaging;

// Resolve TContext inside the owning service. No connection or transaction is held during publication.
public sealed class OutboxStore<TContext>(TContext db, TimeProvider clock) : IOutboxStore where TContext : DbContext
{
    private DbSet<OutboxMessage> Rows => db.Set<OutboxMessage>();
    private bool SqlServer => db.Database.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer";

    private async Task<DateTime> UtcNowAsync(CancellationToken ct) => SqlServer
        ? await db.Database.SqlQueryRaw<DateTime>("SELECT SYSUTCDATETIME() AS [Value]").SingleAsync(ct)
        : clock.GetUtcNow().UtcDateTime;

    private IQueryable<OutboxMessage> Due(DateTime now) => Rows.Where(row =>
        row.PublishedUtc == null && row.NextAttemptUtc <= now &&
        (row.LeaseUntilUtc == null || row.LeaseUntilUtc <= now));

    public async Task<IReadOnlyList<Guid>> DueAsync(int limit, CancellationToken ct)
    {
        var now = await UtcNowAsync(ct);
        var pending = Rows.Where(row => row.PublishedUtc == null);
        var backlog = await pending.GroupBy(_ => 1).Select(group => new
        {
            Count = group.LongCount(),
            Oldest = group.Min(r => r.OccurredAtUtc),
            OldestDue = group.Min(r => r.NextAttemptUtc <= now &&
                (r.LeaseUntilUtc == null || r.LeaseUntilUtc <= now) ? (DateTime?)r.OccurredAtUtc : null)
        }).SingleOrDefaultAsync(ct);
        MessagingMetrics.Backlog(backlog?.Count ?? 0, now - (backlog?.Oldest ?? now),
            now - (backlog?.OldestDue ?? now));
        return await Due(now).OrderBy(r => r.NextAttemptUtc).ThenBy(r => r.MessageId)
            .Select(r => r.MessageId).Take(limit).ToListAsync(ct);
    }

    public async Task<Claim?> TryClaimAsync(Guid id, CancellationToken ct)
    {
        var now = await UtcNowAsync(ct);
        var token = Guid.NewGuid();
        var count = await Due(now).Where(r => r.MessageId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.LeaseToken, token)
                .SetProperty(r => r.LeaseUntilUtc, now.AddSeconds(45))
                .SetProperty(r => r.Attempts, r => r.Attempts + 1), ct);
        if (count == 0) return null;
        return await Rows.AsNoTracking().Where(r => r.MessageId == id && r.LeaseToken == token)
            .Select(r => new Claim(id, token, r.Route, r.Payload, r.Attempts)).SingleOrDefaultAsync(ct);
    }

    public async Task<bool> FinishAsync(Claim claim, PublishOutcome outcome, CancellationToken ct)
    {
        var now = await UtcNowAsync(ct);
        var owned = Rows.Where(r => r.MessageId == claim.MessageId && r.PublishedUtc == null &&
            r.LeaseToken == claim.LeaseToken);
        owned = SqlServer ? owned.Where(r => r.LeaseUntilUtc > DateTime.UtcNow) : owned.Where(r => r.LeaseUntilUtc > now);
        var confirmed = outcome == PublishOutcome.Confirmed;
        var next = confirmed ? now : now + RetryDelay(claim.Attempts);
        var error = confirmed ? null : outcome.ToString();
        DateTime? published = confirmed ? now : null;
        return await owned.ExecuteUpdateAsync(s => s.SetProperty(r => r.PublishedUtc, published)
            .SetProperty(r => r.NextAttemptUtc, next)
            .SetProperty(r => r.LastError, error)
            .SetProperty(r => r.LeaseUntilUtc, (DateTime?)null)
            .SetProperty(r => r.LeaseToken, (Guid?)null), ct) == 1;
    }

    internal static TimeSpan RetryDelay(int attempts)
    {
        var ceiling = Math.Min(300, 1 << Math.Clamp(attempts, 1, 9));
        return TimeSpan.FromSeconds(ceiling * (0.5 + Random.Shared.NextDouble() / 2));
    }
}
