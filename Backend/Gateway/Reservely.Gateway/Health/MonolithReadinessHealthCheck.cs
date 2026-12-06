using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Reservely.Gateway.Health;

public sealed class MonolithReadinessHealthCheck(
    IHttpClientFactory httpClientFactory) : IHealthCheck
{
    public const string HttpClientName = "legacy-api-readiness";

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
                    $"Legacy API readiness returned HTTP {(int)response.StatusCode}.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("Legacy API readiness timed out.");
        }
        catch (HttpRequestException exception)
        {
            return HealthCheckResult.Unhealthy(
                "Legacy API readiness request failed.",
                exception);
        }
    }
}
