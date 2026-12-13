using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Reservely.API.Extensions;
using Reservely.API.Middlewares;
using Reservely.Infrastructure.Extensions;
using Reservely.Infrastructure.Health;
using Reservely.Infrastructure.Seeders;
using Reservely.Security;
using Reserverly.Application.Extensions;
using Serilog;

namespace Reservely.API;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Services.AddOpenApi();
        builder.Services
            .AddHealthChecks()
            .AddCheck(
                "self",
                () => HealthCheckResult.Healthy(),
                tags: ["live", "ready"])
            .AddCheck<SigningKeysHealthCheck>("signing-keys", tags: ["ready"])
            .AddCheck<DatabaseReadinessHealthCheck>(
                "database",
                tags: ["ready"],
                timeout: TimeSpan.FromSeconds(2));

        builder.AddPresentation();
        builder.Services.AddApplication();
        builder.Services.AddInfrastructure(builder.Configuration);

        var app = builder.Build();

        if (!app.Environment.IsEnvironment("Testing"))
        {
            using var scope = app.Services.CreateScope();
            var seeder = scope.ServiceProvider.GetRequiredService<IApplicationSeedingService>();

            await seeder.Seed();
        }

        app.UseMiddleware<ErrorHandlingMiddleware>();

        app.UseSerilogRequestLogging();

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
            app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "v1"));
        }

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

        app.Run();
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
