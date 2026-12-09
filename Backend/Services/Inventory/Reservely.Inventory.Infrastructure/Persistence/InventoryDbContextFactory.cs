using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Reservely.Inventory.Infrastructure.Persistence;

public sealed class InventoryDbContextFactory
    : IDesignTimeDbContextFactory<InventoryDbContext>
{
    private const string ConnectionStringEnvironmentVariable =
        "RESERVELY_DESIGN_TIME_CONNECTION_STRING";

    public InventoryDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(
            ConnectionStringEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Set {ConnectionStringEnvironmentVariable} to the explicit target database connection string before running EF tooling.");
        }

        var options = new DbContextOptionsBuilder<InventoryDbContext>()
            .UseSqlServer(
                connectionString,
                sql => sql.MigrationsHistoryTable(
                    InventoryPersistence.MigrationsHistoryTable,
                    InventoryPersistence.Schema))
            .Options;

        return new InventoryDbContext(options);
    }
}
