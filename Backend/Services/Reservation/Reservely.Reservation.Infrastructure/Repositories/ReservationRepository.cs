using Microsoft.EntityFrameworkCore;
using Reservely.Reservation.Domain.Repositories;
using Reservely.Reservation.Infrastructure.Persistence;
using ReservationEntity = Reservely.Reservation.Domain.Entities.Reservation;

namespace Reservely.Reservation.Infrastructure.Repositories;

internal sealed class ReservationRepository(ReservationDbContext dbContext)
    : IReservationRepository
{
    public Task<ReservationEntity?> GetByIdAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        dbContext.Reservations.AsNoTracking().SingleOrDefaultAsync(
            reservation => reservation.Id == id,
            cancellationToken);

    public Task<ReservationEntity?> GetByIdForUserAsync(
        int id,
        string userId,
        CancellationToken cancellationToken = default) =>
        dbContext.Reservations.AsNoTracking().SingleOrDefaultAsync(
            reservation => reservation.Id == id && reservation.UserId == userId,
            cancellationToken);

    public Task<List<ReservationEntity>> GetAllAsync(CancellationToken cancellationToken = default) =>
        dbContext.Reservations.AsNoTracking().ToListAsync(cancellationToken);

    public Task<List<ReservationEntity>> GetAllForUserAsync(
        string userId,
        CancellationToken cancellationToken = default) =>
        dbContext.Reservations.AsNoTracking()
            .Where(reservation => reservation.UserId == userId)
            .ToListAsync(cancellationToken);
}
