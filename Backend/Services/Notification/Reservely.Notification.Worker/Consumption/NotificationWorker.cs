using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Reservely.Messaging.RabbitMq;
using Reservely.Notification.Worker.Domain;
using Reservely.Notification.Worker.Persistence;

namespace Reservely.Notification.Worker.Consumption;

public sealed class NotificationWorker(IDbContextFactory<NotificationDbContext> factory,
    ISerialSubscription subscription, TimeProvider clock, ILogger<NotificationWorker>? logger = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seconds = 1;
        void Settled() => seconds = 1;
        void Acknowledged()
        {
            Settled();
            NotificationMetrics.Count("acknowledged");
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using (var db = await factory.CreateDbContextAsync(stoppingToken))
                {
                    await db.CheckWritableAsync(stoppingToken);
                }

                await subscription.SubscribeAsync(ReservationNotice.Queue, 1, Acknowledged, Settled, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception)
            {
                logger?.LogWarning("Notification intake unavailable. Retrying.");
            }

            await Task.Delay(TimeSpan.FromSeconds(seconds), clock, stoppingToken);
            seconds = Math.Min(seconds * 2, 30);
        }
    }
}
