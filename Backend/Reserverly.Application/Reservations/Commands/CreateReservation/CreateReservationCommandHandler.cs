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

namespace Reserverly.Application.Reservations.Commands.CreateReservation;

public sealed class CreateReservationCommandHandler(
    ILogger<CreateReservationCommandHandler> logger,
    IReservationRepository reservationRepository,
    IFlightRepository flightRepository,
    IReservationAuthorizationService reservationAuthorizationService,
    IBookingTransactionCoordinator transactionCoordinator,
    IUserContext userContext) : IRequestHandler<CreateReservationCommand, int>
{
    public async Task<int> Handle(
        CreateReservationCommand request,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Creating a reservation for route user {UserId}", request.UserId);
        var currentUser = userContext.GetCurrentUser();
        if (currentUser == null ||
            !string.Equals(currentUser.Id, request.UserId, StringComparison.Ordinal))
        {
            throw new ForbidenException(nameof(CreateReservationCommand));
        }

        return await transactionCoordinator.ExecuteAsync(async transactionToken =>
        {
        var flight = await flightRepository.GetById(request.FlightId)
            ?? throw new NotFoundException(nameof(Flight), request.FlightId.ToString());
        if (flight.Status != FlightStatus.Scheduled)
        {
            throw new InvalidOperationException("Flight is not available");
        }

        if (flight.DepartureTime <= DateTime.UtcNow.AddHours(4))
        {
            throw new InvalidOperationException("Reservation too close to departure");
        }

        var flightClass = flight.FlightClasses
            .FirstOrDefault(item => item.ClassType == request.FlightClassType);
        if (flightClass == null || flightClass.AvailableSeats < request.NumberOfSeats)
        {
            throw new InvalidOperationException("Not enough seats");
        }

        var reservation = new Reservation
        {
            UserId = currentUser.Id,
            NumberOfSeats = request.NumberOfSeats,
            ReservationDate = DateTime.UtcNow,
            ReservationStatus = ReservationStatus.Pending,
            FlightId = flight.Id,
            CabinClassCode = flightClass.ClassType.ToString(),
            PricePerSeat = flightClass.Price,
            Airline = flight.Airline,
            FlightNumber = flight.FlightNumber,
            FlightStatusCode = flight.Status.ToString(),
            Duration = flight.Duration,
            DepartureLounge = flight.DepartureLounge,
            ArrivalLounge = flight.ArrivalLounge,
            DepartureTime = flight.DepartureTime,
            ArrivalTime = flight.ArrivalTime,
            DepartureAirportName = flight.DepartureAirport.Name,
            ArrivalAirportName = flight.ArrivalAirport.Name,
            DepartureCity = flight.DepartureAirport.City,
            DepartureCountry = flight.DepartureAirport.Country,
            ArrivalCity = flight.ArrivalAirport.City,
            ArrivalCountry = flight.ArrivalAirport.Country
        };
        if (!reservationAuthorizationService.Authorize(
                reservation,
                ReservationOperation.Create))
        {
            throw new ForbidenException(nameof(CreateReservationCommand));
        }

        flightClass.AvailableSeats -= request.NumberOfSeats;
        var id = await reservationRepository.CreateAsync(reservation, transactionToken);
        await flightRepository.Update(flight);
        return id;
        }, cancellationToken);
    }
}
