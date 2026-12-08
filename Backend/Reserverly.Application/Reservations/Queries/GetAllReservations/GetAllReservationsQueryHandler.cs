using AutoMapper;
using MediatR;
using Microsoft.Extensions.Logging;
using Reservely.Reservation.Domain.Repositories;
using Reserverly.Application.Reservations.Dto;

namespace Reserverly.Application.Reservations.Queries.GetAllReservations;

public sealed class GetAllReservationsQueryHandler(
    ILogger<GetAllReservationsQueryHandler> logger,
    IMapper mapper,
    IReservationRepository reservationRepository)
    : IRequestHandler<GetAllReservationsQuery, List<ReservationDto>>
{
    public async Task<List<ReservationDto>> Handle(
        GetAllReservationsQuery request,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Getting all reservations");
        var reservations = await reservationRepository.GetAllAsync(cancellationToken);
        return mapper.Map<List<ReservationDto>>(reservations);
    }
}
