using Reservely.Observability;
using Reservely.Messaging;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Reservely.Inventory.Infrastructure.Persistence;
using Reservely.Inventory.Infrastructure.Seeding;
using Reservely.Security;
using Reservely.Inventory.Infrastructure.Holds;

namespace Reservely.Inventory.Api;

public class Program
{
    public static async Task Main(string[] args)
    {
        if (args is ["--probe-ready"])
        {
            Environment.ExitCode = await ReadinessProbe.RunAsync();
            return;
        }
        var builder = WebApplication.CreateBuilder(args);
        builder.AddReservelyTelemetry("reservely.inventory");
        var config = builder.Configuration;
        var connection = config.GetConnectionString("Inventory");
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("ConnectionStrings:Inventory is required.");

        var services = builder.Services;
        services.AddSingleton(new InternalAccess(config));
        services.AddScoped(_ => new SqlConnection(connection));
        services.AddInventoryPersistence(sp => sp.GetRequiredService<SqlConnection>());
        services.AddLocalJwt(config);
        services.AddAuthorization(options => options.AddPolicy("InventoryWrite", policy =>
            policy.RequireRole("Admin").RequireClaim("scope", "inventory.write")));
        var settings = new HoldSettings(config.GetValue("Holds:Minutes", 5), config.GetValue("Holds:ScanSeconds", 30));
        if (settings.Minutes is < 1 or > 240 || settings.ScanSeconds is < 1 or > 3600)
            throw new InvalidOperationException("Invalid hold duration or scan interval.");
        services.AddSingleton(settings);
        services.AddScoped<HoldStore>();
        // A hot flight must not consume the connection pool waiting on one SQL row.
        // Each replica admits one creator per flight. SQL still arbitrates across replicas.
        services.AddSingleton(_ => PartitionedRateLimiter.Create<int, int>(flightId =>
            RateLimitPartition.GetConcurrencyLimiter(flightId, _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = 1,
                QueueLimit = 1024,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst
            })));
        services.AddHostedService<ExpiryWorker>();
        services.AddOutboxDispatch<InventoryDbContext>(builder.Configuration, builder.Environment);
        services.AddProblemDetails();
        services.AddHealthChecks().AddCheck<InventoryReadiness>("inventory", timeout: TimeSpan.FromSeconds(5));

        var app = builder.Build();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            if (db.Database.IsSqlServer()) await db.Database.MigrateAsync();
            else await db.Database.EnsureCreatedAsync();
            await scope.ServiceProvider.GetRequiredService<IInventorySeeder>().SeedAsync();
        }
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapHoldEndpoints();
        app.MapFlights();
        app.MapGet("/internal/flights/export", FlightExport.Export)
            .AddEndpointFilter(app.Services.GetRequiredService<InternalAccess>().ForExport);
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/health/ready");
        await app.RunAsync();
    }
}

internal sealed class InventoryReadiness(InventoryDbContext db, PublicKeyCache keys) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        => await db.Database.CanConnectAsync(cancellationToken) && await keys.EnsureAsync(null, cancellationToken)
            ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
}
