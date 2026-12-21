using Reservely.Observability;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Reservely.Messaging;
using System.Data.Common;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Reservely.Reservation.Api.Health;
using Reservely.Reservation.Infrastructure.Persistence;
using Reservely.Reservation.Infrastructure.Transactions;
using Reservely.Security;

namespace Reservely.Reservation.Api;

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
        builder.AddReservelyTelemetry("reservely.reservation");
        var services = builder.Services;
        var configuration = builder.Configuration;
        var allowDevelopmentHttp = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing");
        var connectionString = configuration.GetConnectionString("ReservelyDB")
            ?? throw new InvalidOperationException(
                "Connection string 'ReservelyDB' is required.");

        services.AddScoped<DbConnection>(_ => new SqlConnection(connectionString));
        services.AddReservationPersistence(
            serviceProvider => serviceProvider.GetRequiredService<DbConnection>());

        services.AddScoped<IDatabaseReadinessProbe, EfDatabaseReadinessProbe>();
        var key = configuration["Inventory:ReservationKey"];
        if (key == null || !Convert.TryFromBase64String(key, new byte[32], out var length) || length != 32)
            throw new InvalidOperationException("Inventory:ReservationKey must be a base64-encoded 32-byte key.");
        if (!Uri.TryCreate(configuration["Inventory:BaseAddress"], UriKind.Absolute, out var address) ||
            address.Scheme is not ("https" or "http") || address.PathAndQuery != "/" ||
            address.Fragment != "" || address.UserInfo != "")
            throw new InvalidOperationException("Inventory:BaseAddress must be an internal HTTP(S) origin.");
        if (!allowDevelopmentHttp && address.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Production Inventory requests require HTTPS.");
        services.AddHttpClient<InventoryClient>("inventory", client =>
        {
            client.BaseAddress = address;
            client.Timeout = TimeSpan.FromSeconds(5);
            client.DefaultRequestHeaders.Add("X-Inventory-Key", key);
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers()
            // Booking recovery owns retries and looks up a possibly committed hold first.
            .AddResilienceHandler("inventory-outage", pipeline => pipeline
                .AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
                {
                    FailureRatio = 0.5, MinimumThroughput = 5,
                    SamplingDuration = TimeSpan.FromSeconds(30), BreakDuration = TimeSpan.FromSeconds(5)
                })
                .AddTimeout(TimeSpan.FromSeconds(4)));
        services.AddScoped<BookingWorkflow>();
        services.AddLocalJwt(configuration);
        if (!allowDevelopmentHttp && new Uri(configuration["Jwt:AuthBaseAddress"]!).Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Production signing key requests require HTTPS.");
        services.AddAuthorization();
        services.AddControllers().ConfigureApiBehaviorOptions(options =>
            options.InvalidModelStateResponseFactory = _ => new BadRequestObjectResult(new { code = "invalid" }));
        services.AddOutboxDispatch<ReservationDbContext>(builder.Configuration, builder.Environment);
        services.AddProblemDetails();
        builder.Services
            .AddHealthChecks()
            .AddCheck(
                "self",
                () => HealthCheckResult.Healthy(),
                tags: ["live", "ready"])
            .AddCheck<InventoryConnectionCheck>("inventory", tags: ["ready"], timeout: TimeSpan.FromSeconds(2))
            .AddCheck<SigningKeysHealthCheck>("signing-keys", tags: ["ready"])
            .AddCheck<DatabaseReadinessHealthCheck>(
                "database",
                tags: ["ready"],
                timeout: TimeSpan.FromSeconds(2));

        if (!builder.Environment.IsEnvironment("Testing")) services.AddHostedService<BookingRecovery>();
        var app = builder.Build();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ReservationDbContext>();
            if (db.Database.IsSqlServer()) await db.Database.MigrateAsync();
        }
        app.UseExceptionHandler();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("live")
        });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("ready")
        });
        app.MapControllers();

        await app.RunAsync();
    }
}

internal sealed class SigningKeysHealthCheck(PublicKeyCache keys) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await keys.EnsureAsync(null, cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("No usable Auth signing keys.");
}

internal sealed class InventoryConnectionCheck(IHttpClientFactory clients) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        using var client = clients.CreateClient("inventory");
        using var response = await client.GetAsync("internal/inventory/holds/ready", cancellationToken);
        return response.StatusCode == System.Net.HttpStatusCode.NoContent
            ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
    }
}
