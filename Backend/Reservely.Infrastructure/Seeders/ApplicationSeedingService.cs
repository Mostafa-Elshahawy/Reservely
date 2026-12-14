using Microsoft.EntityFrameworkCore;
using Reservely.Reservation.Infrastructure.Persistence;

namespace Reservely.Infrastructure.Seeders;

internal sealed class ApplicationSeedingService(
    ReservationDbContext reservationContext) : IApplicationSeedingService
{
    public async Task Seed()
    {
        await reservationContext.Database.MigrateAsync();
    }
}
