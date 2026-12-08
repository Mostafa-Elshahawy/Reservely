using AutoMapper;
using MediatR;
using Microsoft.Extensions.Logging;
using Reservely.Reservation.Domain.Entities;
using Reservely.Reservation.Domain.Repositories;
using Reserverly.Application.Reservations.Dto;
using Reserverly.Application.Users;
using Reserverly.Domain.Exceptions;

namespace Reserverly.Application.Reservations.Queries.GetReservationById;

public sealed class GetReservationsByIdQueryHandler(
    ILogger<GetReservationsByIdQueryHandler> logger,
    IMapper mapper,
    IReservationRepository reservationRepository,
    IUserContext userContext) : IRequestHandler<GetReservationByIdQuery, ReservationDto>
{
    public async Task<ReservationDto> Handle(
        GetReservationByIdQuery request,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Getting reservation {ReservationId}", request.ReservationId);
        Reservation? reservation;
        if (request.UserId == null)
        {
            reservation = await reservationRepository.GetByIdAsync(
                request.ReservationId,
                cancellationToken);
        }
        else
        {
            var currentUser = userContext.GetCurrentUser();
            if (currentUser == null ||
                !string.Equals(currentUser.Id, request.UserId, StringComparison.Ordinal))
            {
                throw new ForbidenException(nameof(GetReservationByIdQuery));
            }

            reservation = await reservationRepository.GetByIdForUserAsync(
                request.ReservationId,
                currentUser.Id,
                cancellationToken);
        }

        if (reservation == null)
        {
            throw new NotFoundException(
                nameof(Reservation),
                request.ReservationId.ToString());
        }

        return mapper.Map<ReservationDto>(reservation);
    }
}
