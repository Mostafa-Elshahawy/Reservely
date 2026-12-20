using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Reservely.Messaging;
using Reservely.Messaging.RabbitMq;
using Reservely.Notification.Worker;
using Reservely.Notification.Worker.Consumption;
using Reservely.Notification.Worker.Delivery;
using Reservely.Notification.Worker.Persistence;

namespace Reservely.Notification.IntegrationTests;

public class StartupTests
{
    internal static HostApplicationBuilder Builder()
    {
        var b = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
            { DisableDefaults = true, EnvironmentName = "Production" });
        b.Configuration["Notification:Enabled"] = "true";
        b.Configuration["Notification:ActivationUtc"] = "2026-12-20T01:02:03.123Z";
        b.Configuration["Messaging:Uri"] = "amqps://worker:sentinel-secret@broker/%2Freservely";
        b.Configuration["ConnectionStrings:ReservelyDB"] =
            "Server=db;Database=reservely;User Id=worker;Password=sentinel-secret;Encrypt=True";
        return b;
    }

    [Fact]
    public async Task DisabledNeedsNoInfrastructure()
    {
        var b = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        NotificationHost.Configure(b);
        using var host = b.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        Assert.Empty(host.Services.GetServices<IHostedService>());
        Assert.Null(host.Services.GetService<IDbContextFactory<NotificationDbContext>>());
        Assert.Null(host.Services.GetService<ISerialSubscription>());
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Notification:ActivationUtc", "2026-12-20T01:02:03.Z")]
    [InlineData("Notification:ActivationUtc", null)]
    [InlineData("Notification:ActivationUtc", "2026-12-20T01:02:03+00:00")]
    [InlineData("Notification:ActivationUtc", "2026-12-20Z")]
    [InlineData("Notification:Sender", "smtp")]
    [InlineData("Messaging:Uri", "amqps://guest:sentinel-secret@broker/%2Freservely")]
    [InlineData("Messaging:Uri", "amqp://worker:sentinel-secret@broker/%2Freservely")]
    [InlineData("ConnectionStrings:ReservelyDB", "Server=db;Database=r;Integrated Security=True;Encrypt=false")]
    [InlineData("ConnectionStrings:ReservelyDB", "Server=db;Database=r;Integrated Security=True;TrustServerCertificate=true")]
    [InlineData("ConnectionStrings:ReservelyDB", "Server=db;Database=r;User Id=worker")]
    [InlineData("ConnectionStrings:ReservelyDB", "sentinel-secret=x")]
    public void InvalidSettingsFailWithoutSecrets(string key, string? value)
    {
        var b = Builder();
        b.Configuration[key] = value;
        var error = Record.Exception(() => NotificationHost.Configure(b));
        Assert.NotNull(error);
        Assert.DoesNotContain("sentinel-secret", error.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyNormalHostRegistersConsumer(bool migrate)
    {
        var b = Builder();
        if (migrate) b.Configuration["Messaging:Uri"] = null;
        else b.Configuration["Notification:ActivationUtc"] = "2026-12-20T10:00:00Z";
        NotificationHost.Configure(b, migrate);
        using var host = b.Build();
        using var scope = host.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var db = services.GetRequiredService<IDbContextFactory<NotificationDbContext>>().CreateDbContext();
        Assert.NotEmpty(db.Database.GetMigrations());
        if (migrate)
        {
            Assert.Empty(services.GetServices<IHostedService>());
            Assert.Null(services.GetService<BrokerOptions>());
            return;
        }
        Assert.IsType<NotificationWorker>(Assert.Single(services.GetServices<IHostedService>()));
        Assert.IsType<NotificationInbox>(services.GetRequiredService<IInboxTransaction>());
        Assert.IsType<LoggingEmailSender>(services.GetRequiredService<IEmailSender>());
    }
}
