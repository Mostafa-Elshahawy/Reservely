using Reservely.Auth.Infrastructure.Seeding;
using Reservely.Inventory.Infrastructure.Seeding;

namespace Reservely.Infrastructure.Seeders;

internal sealed class ApplicationSeedingService(
    IAuthSeeder authSeeder,
    IInventorySeeder inventorySeeder) : IApplicationSeedingService
{
    public async Task Seed()
    {
        await authSeeder.SeedAsync();
        await inventorySeeder.SeedAsync();
    }
}
