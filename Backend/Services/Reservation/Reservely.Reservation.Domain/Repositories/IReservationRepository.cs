using ReservationEntity = Reservely.Reservation.Domain.Entities.Reservation;

namespace Reservely.Reservation.Domain.Repositories;

public interface IReservationRepository
{
    Task<ReservationEntity?> GetByIdAsync(int id, CancellationToken cancellationToken = default);
    Task<ReservationEntity?> GetByIdForUserAsync(
        int id,
        string userId,
        CancellationToken cancellationToken = default);
    Task<List<ReservationEntity>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<List<ReservationEntity>> GetAllForUserAsync(
        string userId,
        CancellationToken cancellationToken = default);
}
