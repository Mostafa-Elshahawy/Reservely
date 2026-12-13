using Microsoft.EntityFrameworkCore;
using Reservely.Inventory.Infrastructure.Persistence;
using Reservely.Inventory.Infrastructure.Seeding;
using Reservely.Reservation.Infrastructure.Persistence;

namespace Reservely.Infrastructure.Seeders;

internal sealed class ApplicationSeedingService(
    InventoryDbContext inventoryContext,
    ReservationDbContext reservationContext,
    IInventorySeeder inventorySeeder) : IApplicationSeedingService
{
    public async Task Seed()
    {
        await inventoryContext.Database.MigrateAsync();
        await reservationContext.Database.MigrateAsync();
        await inventorySeeder.SeedAsync();
    }
}
