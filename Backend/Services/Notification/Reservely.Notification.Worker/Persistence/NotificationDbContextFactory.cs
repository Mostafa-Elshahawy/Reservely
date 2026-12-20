using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Reservely.Notification.Worker.Persistence;

public sealed class NotificationDbContextFactory : IDesignTimeDbContextFactory<NotificationDbContext>
{
    public NotificationDbContext CreateDbContext(string[] args)
    {
        const string variable = "RESERVELY_DESIGN_TIME_CONNECTION_STRING";
        var connectionString = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                $"Set {variable} to the explicit target database connection string before running EF tooling.");

        return new(new DbContextOptionsBuilder<NotificationDbContext>()
            .UseSqlServer(connectionString, sql => sql.MigrationsHistoryTable(
                NotificationDbContext.MigrationsHistoryTable, NotificationDbContext.Schema))
            .Options);
    }
}
