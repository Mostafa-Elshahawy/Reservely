using Microsoft.Extensions.Logging;
using Reservely.Reservation.Domain.Authorization;
using Reserverly.Application.Users;
using ReservationEntity = Reservely.Reservation.Domain.Entities.Reservation;

namespace Reservely.Infrastructure.Services;

public sealed class ReservationAuthorizationService(
    ILogger<ReservationAuthorizationService> logger,
    IUserContext userContext) : IReservationAuthorizationService
{
    public bool Authorize(ReservationEntity reservation, ReservationOperation operation)
    {
        var user = userContext.GetCurrentUser();
        var authorized = user != null && reservation.UserId == user.Id;
        if (authorized)
        {
            logger.LogInformation(
                "User {User} is authorized to {Operation} reservation {Reservation}",
                user!.Email,
                operation,
                reservation.Id);
        }

        return authorized;
    }
}
