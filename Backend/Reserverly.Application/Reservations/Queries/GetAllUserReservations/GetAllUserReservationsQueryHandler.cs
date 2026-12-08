using AutoMapper;
using MediatR;
using Microsoft.Extensions.Logging;
using Reservely.Reservation.Domain.Repositories;
using Reserverly.Application.Reservations.Dto;
using Reserverly.Application.Users;
using Reserverly.Domain.Exceptions;

namespace Reserverly.Application.Reservations.Queries.GetAllUserReservations;

public sealed class GetAllUserReservationsQueryHandler(
    IMapper mapper,
    ILogger<GetAllUserReservationsQueryHandler> logger,
    IReservationRepository reservationRepository,
    IUserContext userContext)
    : IRequestHandler<GetAllUserReservationsQuery, IEnumerable<ReservationDto>>
{
    public async Task<IEnumerable<ReservationDto>> Handle(
        GetAllUserReservationsQuery request,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Getting reservations for route user {UserId}", request.UserId);
        var currentUser = userContext.GetCurrentUser();
        if (currentUser == null ||
            !string.Equals(currentUser.Id, request.UserId, StringComparison.Ordinal))
        {
            throw new ForbidenException(nameof(GetAllUserReservationsQuery));
        }

        var reservations = await reservationRepository.GetAllForUserAsync(
            currentUser.Id,
            cancellationToken);
        return mapper.Map<IEnumerable<ReservationDto>>(reservations);
    }
}
