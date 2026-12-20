using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Reservely.Messaging.RabbitMq;
using Reservely.Notification.Worker.Domain;
using Reservely.Notification.Worker.Persistence;

namespace Reservely.Notification.Worker.Consumption;

public sealed class NotificationWorker(IDbContextFactory<NotificationDbContext> factory,
    ISerialSubscription subscription, TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seconds = 1;
        void Settled() => seconds = 1;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using (var db = await factory.CreateDbContextAsync(stoppingToken))
                    await db.Deliveries.AnyAsync(stoppingToken);

                await subscription.SubscribeAsync(ReservationNotice.Queue, 1, Settled, Settled, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception)
            {
                // A failed readiness probe and a lost subscription both require a fresh channel.
            }

            await Task.Delay(TimeSpan.FromSeconds(seconds), clock, stoppingToken);
            seconds = Math.Min(seconds * 2, 30);
        }
    }
}
