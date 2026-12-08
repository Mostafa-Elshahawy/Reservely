using ReservationEntity = Reservely.Reservation.Domain.Entities.Reservation;

namespace Reservely.Reservation.Domain.Repositories;

public interface IReservationRepository
{
    Task<int> CreateAsync(ReservationEntity reservation, CancellationToken cancellationToken = default);
    Task<ReservationEntity?> GetByIdAsync(int id, CancellationToken cancellationToken = default);
    Task<ReservationEntity?> GetByIdForUserAsync(
        int id,
        string userId,
        CancellationToken cancellationToken = default);
    Task<List<ReservationEntity>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<List<ReservationEntity>> GetAllForUserAsync(
        string userId,
        CancellationToken cancellationToken = default);
    Task UpdateAsync(ReservationEntity reservation, CancellationToken cancellationToken = default);
}
