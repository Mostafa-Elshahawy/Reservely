using Microsoft.Extensions.Diagnostics.HealthChecks;
using Reservely.Security;

namespace Reservely.Gateway.Health;

internal sealed class AuthReadinessHealthCheck(
    IHttpClientFactory factory, PublicKeyCache keys) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        using var client = factory.CreateClient("auth-keys");
        using var response = await client.GetAsync("/health/ready", cancellationToken);
        return response.IsSuccessStatusCode && await keys.EnsureAsync(null, cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Auth or its signing keys are unavailable.");
    }
}
