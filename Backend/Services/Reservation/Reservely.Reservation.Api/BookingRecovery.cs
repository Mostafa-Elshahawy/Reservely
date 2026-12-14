using Reservely.Reservation.Infrastructure.Transactions;

namespace Reservely.Reservation.Api;

internal sealed class BookingRecovery(IServiceScopeFactory scopes, ILogger<BookingRecovery> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var ids = await scope.ServiceProvider.GetRequiredService<BookingWorkflow>().DueAsync(stoppingToken);
                foreach (var id in ids)
                {
                    stoppingToken.ThrowIfCancellationRequested();
                    await using var item = scopes.CreateAsyncScope();
                    await item.ServiceProvider.GetRequiredService<BookingWorkflow>().RecoverOneAsync(id, stoppingToken);
                }
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(error, "Unable to recover pending bookings.");
            }
        }
    }
}
