using Reservely.Messaging;
using Microsoft.EntityFrameworkCore;
using Reservely.Reservation.Domain.Entities;
using ReservationEntity = Reservely.Reservation.Domain.Entities.Reservation;

namespace Reservely.Reservation.Infrastructure.Persistence;

public sealed class ReservationDbContext(DbContextOptions<ReservationDbContext> options)
    : DbContext(options)
{
    public DbSet<BookingOperation> Operations => Set<BookingOperation>();
    public DbSet<ReservationEntity> Reservations => Set<ReservationEntity>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(ReservationPersistence.Schema);
        modelBuilder.AddJournals("Reservation", ReservationPersistence.Schema);
        var reservation = modelBuilder.Entity<ReservationEntity>();
        reservation.ToTable("Reservations", ReservationPersistence.Schema);
        reservation.Property(item => item.UserId).HasMaxLength(450);
        reservation.HasIndex(item => item.UserId);
        reservation.HasIndex(item => item.FlightId);
        reservation.HasIndex(item => item.BookingId).IsUnique();
        reservation.Property(item => item.ReservationStatus).IsConcurrencyToken();

        var operation = modelBuilder.Entity<BookingOperation>();
        operation.ToTable("BookingOperations");
        operation.Property(o => o.UserId).HasMaxLength(450);
        operation.HasIndex(o => new { o.UserId, o.Key }).IsUnique();
        operation.HasIndex(o => new { o.Status, o.NextAttemptUtc });
        operation.Property(o => o.ExpectedPrice).HasPrecision(18, 2);
        operation.Property(o => o.Version).IsConcurrencyToken();
    }
}
