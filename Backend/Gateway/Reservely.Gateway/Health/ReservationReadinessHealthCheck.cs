using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Reservely.Gateway.Health;

public sealed class ReservationReadinessHealthCheck(
    IHttpClientFactory httpClientFactory) : IHealthCheck
{
    public const string HttpClientName = "reservation-readiness";

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync("/health/ready", cancellationToken);

            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy(
                    $"Reservation readiness returned HTTP {(int)response.StatusCode}.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("Reservation readiness timed out.");
        }
        catch (HttpRequestException exception)
        {
            return HealthCheckResult.Unhealthy(
                "Reservation readiness request failed.",
                exception);
        }
    }
}
