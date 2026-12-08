using ReservationEntity = Reservely.Reservation.Domain.Entities.Reservation;

namespace Reservely.Reservation.Domain.Authorization;

public interface IReservationAuthorizationService
{
    bool Authorize(ReservationEntity reservation, ReservationOperation operation);
}

public enum ReservationOperation
{
    Create,
    Read,
    Cancel
}
