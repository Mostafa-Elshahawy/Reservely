using Reservely.Observability;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Reservely.Auth.Api.Features;
using Reservely.Auth.Api.Security;
using Reservely.Auth.Domain.Entities;
using Reservely.Auth.Infrastructure.Persistence;
using Reservely.Auth.Infrastructure.Seeding;

namespace Reservely.Auth.Api;

public partial class Program
{
    public static async Task Main(string[] args)
    {
        if (args is ["--probe-ready"])
        {
            Environment.ExitCode = await ReadinessProbe.RunAsync();
            return;
        }
        var builder = WebApplication.CreateBuilder(args);
        builder.AddReservelyTelemetry("reservely.auth");
        var connection = builder.Configuration.GetConnectionString("Auth");
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("ConnectionStrings:Auth is required.");

        builder.Services.AddAuthPersistence(connection);
        builder.Services.AddIdentityCore<User>(options =>
        {
            options.Password.RequiredLength = 12;
            options.User.RequireUniqueEmail = true;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        })
        .AddRoles<IdentityRole>()
        .AddEntityFrameworkStores<AuthDbContext>();
        builder.Services.AddHealthChecks().AddCheck<AuthDatabaseCheck>("auth-database");

        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<SigningKeyRing>();
        builder.Services.AddSingleton<AccessTokenIssuer>();
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<SigningKeyRing, TimeProvider>(AccessTokenIssuer.ConfigureBearer);
        builder.Services.AddAuthorization();
        builder.Services.AddProblemDetails();
        builder.Services.AddScoped<RefreshSessions>();

        var app = builder.Build();
        var keys = app.Services.GetRequiredService<SigningKeyRing>();
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.MapSessions();
        app.MapUsers();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapDiscovery(keys);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            if (db.Database.IsSqlServer())
                await db.Database.MigrateAsync();
            else
                await db.Database.EnsureCreatedAsync();

            await scope.ServiceProvider.GetRequiredService<IAuthSeeder>().SeedAsync();
        }

        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/health/ready");
        await app.RunAsync();
    }
}

internal sealed class AuthDatabaseCheck(AuthDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy();
}
