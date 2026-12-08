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
        modelBuilder.Entity<ReservationEntity>()
            .ToTable("Reservations", ReservationPersistence.Schema);
    }
}
