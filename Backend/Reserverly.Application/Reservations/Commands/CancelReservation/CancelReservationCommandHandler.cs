using MediatR;
using Microsoft.Extensions.Logging;
using Reservely.Inventory.Domain.Entities;
using Reservely.Inventory.Domain.Repositories;
using Reservely.Reservation.Domain.Authorization;
using Reservely.Reservation.Domain.Entities;
using Reservely.Reservation.Domain.Repositories;
using Reserverly.Application.Reservations.Transactions;
using Reserverly.Application.Users;
using Reserverly.Domain.Exceptions;

namespace Reserverly.Application.Reservations.Commands.UpdateReservation;

public sealed class CancelReservationCommandHandler(
    IReservationRepository reservationRepository,
    IFlightRepository flightRepository,
    IReservationAuthorizationService reservationAuthorizationService,
    IBookingTransactionCoordinator transactionCoordinator,
    IUserContext userContext,
    ILogger<CancelReservationCommandHandler> logger)
    : IRequestHandler<CancelReservationCommand, int>
{
    public async Task<int> Handle(
        CancelReservationCommand request,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Cancelling reservation {ReservationId}", request.ReservationId);
        var currentUser = userContext.GetCurrentUser();
        if (currentUser == null ||
            !string.Equals(currentUser.Id, request.UserId, StringComparison.Ordinal))
        {
            throw new ForbidenException(nameof(CancelReservationCommand));
        }

        return await transactionCoordinator.ExecuteAsync(async transactionToken =>
        {
        var reservation = await reservationRepository.GetByIdForUserAsync(
            request.ReservationId,
            currentUser.Id,
            transactionToken);
        if (reservation == null)
        {
            throw new NotFoundException(
                nameof(Reservation),
                request.ReservationId.ToString());
        }

        if (!reservationAuthorizationService.Authorize(
                reservation,
                ReservationOperation.Cancel))
        {
            throw new ForbidenException(nameof(CancelReservationCommand));
        }

        if (reservation.ReservationStatus == ReservationStatus.Cancelled)
        {
            throw new InvalidOperationException("Reservation is already cancelled");
        }

        if (reservation.DepartureTime <= DateTime.UtcNow.AddHours(24))
        {
            throw new InvalidOperationException(
                "Cancellation is not allowed within 24 hours of departure");
        }

        var flight = await flightRepository.GetById(reservation.FlightId);
        if (flight != null &&
            Enum.TryParse<FlightClassType>(reservation.CabinClassCode, out var cabinClass))
        {
            var flightClass = flight.FlightClasses
                .FirstOrDefault(item => item.ClassType == cabinClass);
            if (flightClass != null)
            {
                flightClass.AvailableSeats += reservation.NumberOfSeats;
                await flightRepository.Update(flight);
            }
        }

        reservation.ReservationStatus = ReservationStatus.Cancelled;
        reservation.UpdatedAt = DateTime.UtcNow;
        await reservationRepository.UpdateAsync(reservation, transactionToken);
        return reservation.Id;
        }, cancellationToken);
    }
}
