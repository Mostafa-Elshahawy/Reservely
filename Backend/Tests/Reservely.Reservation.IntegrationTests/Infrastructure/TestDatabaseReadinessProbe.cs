using Reservely.Reservation.Api.Health;

namespace Reservely.Reservation.IntegrationTests.Infrastructure;

internal sealed class TestDatabaseReadinessProbe : IDatabaseReadinessProbe
{
    public bool IsReady { get; set; } = true;

    public Task<bool> CanConnectAsync(CancellationToken cancellationToken) =>
        Task.FromResult(IsReady);
}
