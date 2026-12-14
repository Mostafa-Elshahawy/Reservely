using Microsoft.EntityFrameworkCore;
using Reservely.Reservation.Domain.Entities;
using Reservely.Reservation.Infrastructure.Persistence;

namespace Reservely.Reservation.Infrastructure.Transactions;

internal sealed class OperationLease(ReservationDbContext db, TimeProvider clock)
{
    public async Task<DateTime> NowAsync(CancellationToken ct) => db.Database.IsSqlServer()
        ? await db.Database.SqlQueryRaw<DateTime>("SELECT SYSUTCDATETIME() AS [Value]").SingleAsync(ct)
        : clock.GetUtcNow().UtcDateTime;

    public async Task<Guid?> TryClaimAsync(Guid id, CancellationToken ct)
    {
        var now = await NowAsync(ct);
        var token = Guid.NewGuid();
        var claimed = await db.Operations.Where(o => o.Id == id && o.Status == 0 && o.NextAttemptUtc <= now)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Version, token)
                .SetProperty(o => o.NextAttemptUtc, now.AddSeconds(45))
                .SetProperty(o => o.Attempts, o => o.Attempts + 1), ct);
        return claimed == 1 ? token : null;
    }

    private IQueryable<BookingOperation> Owned(Guid id, Guid token, DateTime now)
    {
        var query = db.Operations.Where(o => o.Id == id && o.Version == token && o.Status == 0);
        return db.Database.IsSqlServer()
            ? query.Where(o => o.NextAttemptUtc > DateTime.UtcNow)
            : query.Where(o => o.NextAttemptUtc > now);
    }

    // This update locks the journal row until all related writes have committed.
    public async Task RenewAsync(BookingOperation op, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction == null) throw new InvalidOperationException();
        var now = await NowAsync(ct);
        var until = now.AddSeconds(45);
        var count = await Owned(op.Id, op.Version, now)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.NextAttemptUtc, until), ct);
        if (count != 1) throw new DbUpdateConcurrencyException("Operation lease expired.");
        op.NextAttemptUtc = until;
    }

    public async Task RetryAsync(BookingOperation op, CancellationToken ct)
    {
        var now = await NowAsync(ct);
        var next = now.AddSeconds(Math.Min(60, 2 * op.Attempts));
        await Owned(op.Id, op.Version, now).ExecuteUpdateAsync(s => s.SetProperty(o => o.NextAttemptUtc, next), ct);
    }
}
