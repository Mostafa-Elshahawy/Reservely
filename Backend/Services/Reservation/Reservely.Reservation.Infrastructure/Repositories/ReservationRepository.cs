using Microsoft.EntityFrameworkCore;
using Reservely.Reservation.Domain.Repositories;
using Reservely.Reservation.Infrastructure.Persistence;
using ReservationEntity = Reservely.Reservation.Domain.Entities.Reservation;

namespace Reservely.Reservation.Infrastructure.Repositories;

internal sealed class ReservationRepository(ReservationDbContext dbContext)
    : IReservationRepository
{
    public async Task<int> CreateAsync(
        ReservationEntity reservation,
        CancellationToken cancellationToken = default)
    {
        await dbContext.Reservations.AddAsync(reservation, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        return reservation.Id;
    }

    public Task<ReservationEntity?> GetByIdAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        dbContext.Reservations.SingleOrDefaultAsync(
            reservation => reservation.Id == id,
            cancellationToken);

    public Task<ReservationEntity?> GetByIdForUserAsync(
        int id,
        string userId,
        CancellationToken cancellationToken = default) =>
        dbContext.Reservations.SingleOrDefaultAsync(
            reservation => reservation.Id == id && reservation.UserId == userId,
            cancellationToken);

    public Task<List<ReservationEntity>> GetAllAsync(CancellationToken cancellationToken = default) =>
        dbContext.Reservations.ToListAsync(cancellationToken);

    public Task<List<ReservationEntity>> GetAllForUserAsync(
        string userId,
        CancellationToken cancellationToken = default) =>
        dbContext.Reservations
            .Where(reservation => reservation.UserId == userId)
            .ToListAsync(cancellationToken);

    public async Task UpdateAsync(
        ReservationEntity reservation,
        CancellationToken cancellationToken = default)
    {
        dbContext.Reservations.Update(reservation);
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
