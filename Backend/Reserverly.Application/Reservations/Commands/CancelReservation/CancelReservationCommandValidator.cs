using FluentValidation;

namespace Reserverly.Application.Reservations.Commands.UpdateReservation;

public sealed class CancelReservationCommandValidator
    : AbstractValidator<CancelReservationCommand>
{
    public CancelReservationCommandValidator()
    {
        RuleFor(command => command.ReservationId).GreaterThan(0);
        RuleFor(command => command.UserId).NotEmpty();
    }
}
