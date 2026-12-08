using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Reservely.Reservation.Infrastructure.Persistence;

public sealed class ReservationDbContextFactory
    : IDesignTimeDbContextFactory<ReservationDbContext>
{
    public ReservationDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<ReservationDbContext>()
            .UseSqlServer(
                "Server=localhost;Database=ReservelyDesignTime;Trusted_Connection=True;TrustServerCertificate=True",
                sql => sql.MigrationsHistoryTable(
                    ReservationPersistence.MigrationsHistoryTable,
                    ReservationPersistence.Schema))
            .Options;

        return new ReservationDbContext(options);
    }
}
