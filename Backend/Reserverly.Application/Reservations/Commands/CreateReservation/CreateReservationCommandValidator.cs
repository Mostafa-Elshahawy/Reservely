using FluentValidation;
using Reservely.Inventory.Domain.Repositories;

namespace Reserverly.Application.Reservations.Commands.CreateReservation;

public class CreateReservationCommandValidator : AbstractValidator<CreateReservationCommand>
{
    public CreateReservationCommandValidator()
    {
        RuleFor(x => x.NumberOfSeats)
           .GreaterThan(0)
           .WithMessage("Number of seats must be at least 1");
    }
}
