using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Reservely.Reservation.Api.Health;

public sealed class DatabaseReadinessHealthCheck(IDatabaseReadinessProbe probe)
    : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await probe.CanConnectAsync(cancellationToken)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("The database is unavailable.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy(
                "The database readiness probe failed.",
                exception);
        }
    }
}
