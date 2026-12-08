using MediatR;

namespace Reserverly.Application.Reservations.Commands.UpdateReservation;

public record CancelReservationCommand(int ReservationId, string UserId) : IRequest<int>
{
}
