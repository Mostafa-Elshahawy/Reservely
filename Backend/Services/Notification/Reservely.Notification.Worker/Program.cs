using Reservely.Observability;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Reservely.Messaging;
using Reservely.Messaging.RabbitMq;
using Reservely.Notification.Worker.Consumption;
using Reservely.Notification.Worker.Delivery;
using Reservely.Notification.Worker.Persistence;

namespace Reservely.Notification.Worker;

public static class NotificationHost
{
    public static async Task<int> Main(string[] args)
    {
        var migrate = args.Contains("--migrate");
        try
        {
            var builder = Host.CreateApplicationBuilder(args.Where(a => a != "--migrate").ToArray());
            Configure(builder, migrate);
            using var host = builder.Build();
            if (migrate)
            {
                var factory = host.Services.GetRequiredService<IDbContextFactory<NotificationDbContext>>();
                await using var db = await factory.CreateDbContextAsync();
                await db.Database.MigrateAsync();
            }
            else
                await host.RunAsync();
            return 0;
        }
        catch (Exception)
        {
            Console.Error.WriteLine(migrate ? "Notification migration failed." : "Notification host failed.");
            return 1;
        }
    }

    public static void Configure(HostApplicationBuilder builder, bool migrate = false)
    {
        var services = builder.Services;
        // Provider-specific rules can otherwise expose SQL errors and connection details.
        services.PostConfigure<LoggerFilterOptions>(filters =>
        {
            filters.Rules.Clear();
            filters.MinLevel = LogLevel.None;
            filters.Rules.Add(new(null, "Reservely.Notification.Worker", LogLevel.Information, null));
        });

        var settings = migrate ? null : NotificationOptions.Load(builder.Configuration, builder.Environment);
        if (settings is { Enabled: false }) return;

        var connection = settings?.ConnectionString ?? NotificationOptions.LoadSql(builder.Configuration, builder.Environment);
        services.AddDbContextFactory<NotificationDbContext>(options => options.UseSqlServer(connection,
            sql => sql.MigrationsHistoryTable(NotificationDbContext.MigrationsHistoryTable, NotificationDbContext.Schema)));
        if (settings is null) return;
        builder.AddReservelyTelemetry("reservely.notification");

        services.AddSingleton(settings);
        services.AddSingleton(settings.Broker!);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IEmailSender, LoggingEmailSender>();
        services.AddSingleton<InboxConsumer>();
        services.AddSingleton<ISerialSubscription, RabbitConsumer>();
        services.AddScoped<DeliveryStore>();
        services.AddScoped<AttemptStore>();
        services.AddScoped<DeliveryProcessor>();
        services.AddScoped<IInboxTransaction>(s => new NotificationInbox(s.GetRequiredService<DeliveryStore>(),
            s.GetRequiredService<DeliveryProcessor>(), settings.ActivationUtc));
        services.AddHostedService<NotificationWorker>();
    }
}
