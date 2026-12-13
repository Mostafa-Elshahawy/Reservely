using Microsoft.EntityFrameworkCore;
using Reservely.Inventory.Infrastructure.Persistence;
using Reservely.Reservation.Infrastructure.Persistence;

namespace Reservely.Infrastructure.Health;

internal sealed class EfDatabaseReadinessProbe(
    InventoryDbContext inventoryContext,
    ReservationDbContext reservationContext) : IDatabaseReadinessProbe
{
    public async Task<bool> CanConnectAsync(CancellationToken cancellationToken) =>
        await inventoryContext.Database.CanConnectAsync(cancellationToken) &&
        await reservationContext.Database.CanConnectAsync(cancellationToken);
}
