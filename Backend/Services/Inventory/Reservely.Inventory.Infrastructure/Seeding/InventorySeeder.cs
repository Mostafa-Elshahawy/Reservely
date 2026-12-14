using Microsoft.EntityFrameworkCore;
using Reservely.Inventory.Domain.Entities;
using Reservely.Inventory.Infrastructure.Persistence;

namespace Reservely.Inventory.Infrastructure.Seeding;

public interface IInventorySeeder
{
    Task SeedAsync(CancellationToken cancellationToken = default);
}

internal sealed class InventorySeeder(InventoryDbContext dbContext) : IInventorySeeder
{
    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        if (dbContext.Database.IsSqlServer())
            await dbContext.Database.ExecuteSqlRawAsync(
                "SELECT TOP (1) Id FROM [inventory].[Airports] WITH (UPDLOCK, HOLDLOCK)", cancellationToken);
        if (await dbContext.Airports.AnyAsync(cancellationToken))
        {
            return;
        }

        dbContext.Airports.AddRange(
            new Airport { Name = "Cairo International Airport", City = "Cairo", Country = "Egypt", Gates = 20 },
            new Airport { Name = "Heathrow Airport", City = "London", Country = "UK", Gates = 18 },
            new Airport { Name = "Charles de Gaulle Airport", City = "Paris", Country = "France", Gates = 10 },
            new Airport { Name = "Dubai International Airport", City = "Dubai", Country = "UAE", Gates = 14 },
            new Airport { Name = "JFK International Airport", City = "New York", Country = "USA", Gates = 13 },
            new Airport { Name = "King Abdulaziz Airport", City = "Jeddah", Country = "Saudi Arabia", Gates = 16 });
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
