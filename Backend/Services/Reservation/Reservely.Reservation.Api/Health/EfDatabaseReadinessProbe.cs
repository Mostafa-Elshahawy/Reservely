using Microsoft.EntityFrameworkCore;
using Reservely.Reservation.Infrastructure.Persistence;

namespace Reservely.Reservation.Api.Health;

internal sealed class EfDatabaseReadinessProbe(
    ReservationDbContext reservationContext) : IDatabaseReadinessProbe
{
    public async Task<bool> CanConnectAsync(CancellationToken cancellationToken) =>
        await reservationContext.Database.CanConnectAsync(cancellationToken);
}
