using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Reservely.Auth.Infrastructure.Persistence;

public sealed class AuthDbContextFactory : IDesignTimeDbContextFactory<AuthDbContext>
{
    private const string ConnectionStringEnvironmentVariable =
        "RESERVELY_DESIGN_TIME_CONNECTION_STRING";

    public AuthDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(
            ConnectionStringEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Set {ConnectionStringEnvironmentVariable} to the explicit target database connection string before running EF tooling.");
        }

        var options = new DbContextOptionsBuilder<AuthDbContext>()
            .UseSqlServer(
                connectionString,
                sql => sql.MigrationsHistoryTable(
                    AuthPersistence.MigrationsHistoryTable,
                    AuthPersistence.Schema))
            .Options;

        return new AuthDbContext(options);
    }
}
