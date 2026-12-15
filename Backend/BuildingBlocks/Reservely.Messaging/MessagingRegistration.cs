using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Reservely.Messaging.RabbitMq;

namespace Reservely.Messaging;

public static class MessagingRegistration
{
    public static void AddOutboxDispatch<TContext>(this IServiceCollection services,
        IConfiguration configuration, IHostEnvironment environment) where TContext : DbContext
    {
        if (!bool.Parse(configuration["Messaging:DispatchEnabled"] ?? "false")) return;
        var broker = new BrokerOptions(configuration["Messaging:Uri"],
            environment.IsDevelopment() || environment.IsEnvironment("Testing"));
        services.AddSingleton(broker);
        services.AddSingleton<IEventTransport, RabbitPublisher>();
        services.AddScoped<IOutboxStore, OutboxStore<TContext>>();
        services.AddScoped<OutboxDispatcher>();
        services.AddHostedService<DispatchWorker>();
    }
}

internal sealed class DispatchWorker(IServiceScopeFactory scopes, ILogger<DispatchWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError("Outbox polling failed with {ErrorKind}", ex.GetType().Name);
            }
        }
    }
}
