using Microsoft.EntityFrameworkCore;
using Reservely.Auth.Infrastructure.Persistence;
using Reservely.Inventory.Infrastructure.Persistence;
using Reservely.Reservation.Infrastructure.Persistence;

namespace Reservely.Infrastructure.Health;

internal sealed class EfDatabaseReadinessProbe(
    AuthDbContext authContext,
    InventoryDbContext inventoryContext,
    ReservationDbContext reservationContext) : IDatabaseReadinessProbe
{
    public async Task<bool> CanConnectAsync(CancellationToken cancellationToken) =>
        await authContext.Database.CanConnectAsync(cancellationToken) &&
        await inventoryContext.Database.CanConnectAsync(cancellationToken) &&
        await reservationContext.Database.CanConnectAsync(cancellationToken);
}
