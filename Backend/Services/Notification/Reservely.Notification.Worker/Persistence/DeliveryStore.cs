using Microsoft.EntityFrameworkCore;
using Reservely.Notification.Worker.Domain;
using static Reservely.Notification.Worker.Domain.NotificationDelivery;

namespace Reservely.Notification.Worker.Persistence;

public sealed class DeliveryStore(IDbContextFactory<NotificationDbContext> factory)
{
    public async Task<Registration> RegisterAsync(ReservationNotice notice, ReadOnlyMemory<byte> payloadHash,
        DateTime cutoffUtc, CancellationToken ct)
    {
        if (payloadHash.Length != 32 || notice.FactHash.Length != 32 || cutoffUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Expected SHA-256 hashes and a UTC cutoff.");

        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.LockMessageAsync(notice.MessageId, ct);
        await db.LockReservationAsync(notice.ReservationId, ct);

        var receipt = await db.Receipts.FindAsync([ReservationNotice.Queue, notice.MessageId, Email], ct);
        var delivery = await db.Deliveries.SingleOrDefaultAsync(d => d.ReservationId == notice.ReservationId
            && d.Revision == notice.Revision && d.Channel == Email, ct);

        if (receipt != null && (receipt.DeliveryId != delivery?.Id || !payloadHash.Span.SequenceEqual(receipt.PayloadHash)))
            return new(receipt.DeliveryId, Disposition.Conflict);
        if (delivery != null && !notice.FactHash.AsSpan().SequenceEqual(delivery.FactHash))
            return new(delivery.Id, Disposition.Conflict);

        delivery ??= await CreateAsync(db, notice, cutoffUtc, ct);
        if (receipt == null)
        {
            db.Receipts.Add(new NotificationReceipt
            {
                MessageId = notice.MessageId,
                DeliveryId = delivery.Id,
                PayloadHash = payloadHash.ToArray()
            });
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return new(delivery.Id, delivery.State switch
        {
            DeliveryState.Pending or DeliveryState.InFlight => Disposition.Eligible,
            DeliveryState.Suppressed => Disposition.Suppressed,
            DeliveryState.Simulated => Disposition.Simulated,
            DeliveryState.Rejected => Disposition.Rejected,
            DeliveryState.Uncertain => Disposition.Uncertain,
            _ => throw new InvalidOperationException("Unknown notification state.")
        });
    }

    private static async Task<NotificationDelivery> CreateAsync(NotificationDbContext db,
        ReservationNotice notice, DateTime cutoffUtc, CancellationToken ct)
    {
        var revision = await db.ReservationRevisions.FindAsync([notice.ReservationId], ct);
        if (revision == null)
        {
            revision = new ReservationRevision { ReservationId = notice.ReservationId };
            db.ReservationRevisions.Add(revision);
        }

        var delivery = new NotificationDelivery
        {
            ReservationId = notice.ReservationId,
            Revision = notice.Revision,
            FactHash = notice.FactHash
        };
        db.Deliveries.Add(delivery);
        if (notice.Revision < revision.HighestRevision)
            delivery.Suppress("superseded");
        else if (notice.OccurredAtUtc < cutoffUtc)
            delivery.Suppress("before_cutoff");

        if (notice.Revision > revision.HighestRevision)
        {
            revision.HighestRevision = notice.Revision;
            var pending = await db.Deliveries.Where(d => d.ReservationId == notice.ReservationId
                && d.Revision < notice.Revision && d.State == DeliveryState.Pending).ToListAsync(ct);
            foreach (var older in pending)
                older.Suppress("superseded");
        }
        return delivery;
    }
}
