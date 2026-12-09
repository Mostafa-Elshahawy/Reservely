using Microsoft.EntityFrameworkCore;
using ReservationEntity = Reservely.Reservation.Domain.Entities.Reservation;

namespace Reservely.Reservation.Infrastructure.Persistence;

public sealed class ReservationDbContext(DbContextOptions<ReservationDbContext> options)
    : DbContext(options)
{
    public DbSet<ReservationEntity> Reservations => Set<ReservationEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(ReservationPersistence.Schema);
        var reservation = modelBuilder.Entity<ReservationEntity>();
        reservation.ToTable("Reservations", ReservationPersistence.Schema);
        reservation.Property(item => item.UserId).HasMaxLength(450);
        reservation.HasIndex(item => item.UserId);
        reservation.HasIndex(item => item.FlightId);
    }
}
