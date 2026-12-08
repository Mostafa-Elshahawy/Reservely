using Microsoft.EntityFrameworkCore;
using Reservely.Auth.Infrastructure.Persistence;
using Reservely.Auth.Infrastructure.Seeding;
using Reservely.Inventory.Infrastructure.Persistence;
using Reservely.Inventory.Infrastructure.Seeding;
using Reservely.Reservation.Infrastructure.Persistence;

namespace Reservely.Infrastructure.Seeders;

internal sealed class ApplicationSeedingService(
    AuthDbContext authContext,
    InventoryDbContext inventoryContext,
    ReservationDbContext reservationContext,
    IAuthSeeder authSeeder,
    IInventorySeeder inventorySeeder) : IApplicationSeedingService
{
    public async Task Seed()
    {
        await authContext.Database.MigrateAsync();
        await inventoryContext.Database.MigrateAsync();
        await reservationContext.Database.MigrateAsync();
        await authSeeder.SeedAsync();
        await inventorySeeder.SeedAsync();
    }
}
