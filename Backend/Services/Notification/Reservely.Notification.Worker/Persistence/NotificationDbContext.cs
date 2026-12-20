using Microsoft.EntityFrameworkCore;
using Reservely.Notification.Worker.Domain;

namespace Reservely.Notification.Worker.Persistence;

public sealed class NotificationDbContext(DbContextOptions<NotificationDbContext> options) : DbContext(options)
{
    public const string Schema = "notification";
    public const string MigrationsHistoryTable = "__EFMigrationsHistory";

    public DbSet<NotificationDelivery> Deliveries => Set<NotificationDelivery>();
    public DbSet<NotificationReceipt> Receipts => Set<NotificationReceipt>();
    public DbSet<ReservationRevision> ReservationRevisions => Set<ReservationRevision>();
    public DbSet<DeliveryAttempt> Attempts => Set<DeliveryAttempt>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema(Schema);
        var revision = model.Entity<ReservationRevision>();
        revision.HasKey(x => x.ReservationId);
        revision.Property(x => x.ReservationId).ValueGeneratedNever();

        var delivery = model.Entity<NotificationDelivery>();
        delivery.HasIndex(x => new { x.ReservationId, x.Revision, x.Channel }).IsUnique();
        delivery.Property(x => x.Channel).HasMaxLength(16);
        delivery.Property(x => x.FactHash).HasMaxLength(32).IsFixedLength();
        delivery.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
        delivery.Property(x => x.ReasonCode).HasMaxLength(64);
        delivery.Property(x => x.ProviderReceipt).HasMaxLength(128);
        delivery.Property(x => x.ClaimExpiresUtc).HasConversion<DateTime?>(
            x => x, x => x.HasValue ? DateTime.SpecifyKind(x.Value, DateTimeKind.Utc) : null);
        delivery.Property(x => x.NextAttemptUtc).HasConversion<DateTime?>(
            x => x, x => x.HasValue ? DateTime.SpecifyKind(x.Value, DateTimeKind.Utc) : null);

        var receipt = model.Entity<NotificationReceipt>();
        receipt.HasKey(x => new { x.Subscription, x.MessageId, x.Channel });
        receipt.Property(x => x.Subscription).HasMaxLength(128);
        receipt.Property(x => x.Channel).HasMaxLength(16);
        receipt.Property(x => x.PayloadHash).HasMaxLength(32).IsFixedLength();
        receipt.HasOne<NotificationDelivery>().WithMany().HasForeignKey(x => x.DeliveryId);

        var attempt = model.Entity<DeliveryAttempt>();
        attempt.HasKey(x => new { x.DeliveryId, x.Ordinal });
        attempt.HasOne<NotificationDelivery>().WithMany().HasForeignKey(x => x.DeliveryId);
        attempt.Property(x => x.Outcome).HasMaxLength(32);
        attempt.Property(x => x.ReasonCode).HasMaxLength(64);
        attempt.Property(x => x.StartedUtc).HasConversion(
            x => x, x => DateTime.SpecifyKind(x, DateTimeKind.Utc));
        attempt.Property(x => x.FinishedUtc).HasConversion<DateTime?>(
            x => x, x => x.HasValue ? DateTime.SpecifyKind(x.Value, DateTimeKind.Utc) : null);
    }

    internal Task LockReservationAsync(int reservationId, CancellationToken ct) =>
        LockAsync($"notification:reservation:{reservationId}", ct);

    internal Task LockMessageAsync(Guid messageId, CancellationToken ct) =>
        LockAsync($"notification:message:{messageId:N}", ct);

    private Task LockAsync(string resource, CancellationToken ct)
    {
        // SQLite's default EF transaction starts with BEGIN IMMEDIATE.
        if (!Database.IsSqlServer()) return Task.CompletedTask;
        return Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource = {resource},
                @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000;
            IF @result < 0 THROW 51000, 'Notification lock unavailable.', 1;
            """, ct);
    }
}
