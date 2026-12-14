namespace Reservely.Reservation.Api.Health;

public interface IDatabaseReadinessProbe
{
    Task<bool> CanConnectAsync(CancellationToken cancellationToken);
}
