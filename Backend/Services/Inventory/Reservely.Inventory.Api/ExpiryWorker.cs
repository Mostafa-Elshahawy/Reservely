using Reservely.Inventory.Infrastructure.Holds;

namespace Reservely.Inventory.Api;

internal sealed class ExpiryWorker(IServiceScopeFactory scopes, HoldSettings settings,
    ILogger<ExpiryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(settings.ScanSeconds));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<HoldStore>();
                while (await store.ExpireAsync(stoppingToken) == 100)
                    stoppingToken.ThrowIfCancellationRequested();
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(error, "Could not expire inventory holds. Retrying at next scan.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
