using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Reservely.Reservation.Infrastructure.Persistence;

public sealed class ReservationDbContextFactory
    : IDesignTimeDbContextFactory<ReservationDbContext>
{
    private const string ConnectionStringEnvironmentVariable =
        "RESERVELY_DESIGN_TIME_CONNECTION_STRING";

    public ReservationDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(
            ConnectionStringEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Set {ConnectionStringEnvironmentVariable} to the explicit target database connection string before running EF tooling.");
        }

        var options = new DbContextOptionsBuilder<ReservationDbContext>()
            .UseSqlServer(
                connectionString,
                sql => sql.MigrationsHistoryTable(
                    ReservationPersistence.MigrationsHistoryTable,
                    ReservationPersistence.Schema))
            .Options;

        return new ReservationDbContext(options);
    }
}
