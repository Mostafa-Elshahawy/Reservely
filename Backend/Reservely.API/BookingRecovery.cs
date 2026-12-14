using Reservely.Reservation.Infrastructure.Transactions;

namespace Reservely.API;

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
                await scope.ServiceProvider.GetRequiredService<BookingWorkflow>().RecoverAsync(stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(error, "Unable to recover pending bookings.");
            }
        }
    }
}
