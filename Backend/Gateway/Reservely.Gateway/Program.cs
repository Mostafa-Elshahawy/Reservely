using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Reservely.Gateway.Configuration;
using Reservely.Gateway.Health;
using Reservely.Gateway.Middleware;
using Reservely.Gateway.RateLimiting;
using Reservely.Gateway.Responses;
using Reservely.Gateway.Transforms;
using Reservely.Security;
using Yarp.ReverseProxy.Transforms;

namespace Reservely.Gateway;

public class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        var gatewayOptions = builder.Configuration
            .GetRequiredSection(GatewayOptions.SectionName)
            .Get<GatewayOptions>()
            ?? throw new InvalidOperationException("Gateway configuration is required.");
        builder.Services.AddLocalJwt(builder.Configuration);
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy("Admin", policy => policy.RequireRole("Admin"));
            options.AddPolicy("User", policy => policy.RequireRole("User"));
        });
        var authBaseAddress = new Uri(builder.Configuration["Jwt:AuthBaseAddress"]!);
        var inventoryAddress = new Uri(builder.Configuration["Gateway:InventoryBaseAddress"]!);
        var (routes, clusters) = GatewayRoutes.Create(gatewayOptions.UpstreamBaseAddress, authBaseAddress, inventoryAddress);

        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = gatewayOptions.MaxRequestBodyBytes;
        });
        builder.Services.AddProblemDetails();
        builder.Services.AddCors(options =>
        {
            options.AddPolicy("frontend", policy =>
                policy
                    .WithOrigins(gatewayOptions.AllowedOrigins)
                    .AllowCredentials()
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .WithExposedHeaders("Retry-After", "X-Correlation-ID"));
        });
        builder.Services.AddRateLimiter(options =>
        {
            options.AddPolicy(GatewayRateLimitPolicies.Session, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 10,
                        Window = TimeSpan.FromMinutes(1)
                    }));
            options.AddPolicy(GatewayRateLimitPolicies.PublicSearch, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = gatewayOptions.PublicSearchPermitLimit,
                        Window = TimeSpan.FromSeconds(gatewayOptions.PublicSearchWindowSeconds),
                        QueueLimit = 0,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        AutoReplenishment = true
                    }));
            options.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = Math
                        .Ceiling(retryAfter.TotalSeconds)
                        .ToString(CultureInfo.InvariantCulture);
                }

                var problemDetailsService = context.HttpContext.RequestServices
                    .GetRequiredService<IProblemDetailsService>();
                await GatewayProblemDetails.WriteAsync(
                    context.HttpContext,
                    problemDetailsService,
                    StatusCodes.Status429TooManyRequests,
                    "Too many requests",
                    cancellationToken);
            };
        });
        builder.Services.AddHttpClient(
            MonolithReadinessHealthCheck.HttpClientName,
            client =>
            {
                client.BaseAddress = gatewayOptions.UpstreamBaseAddress;
                client.Timeout = TimeSpan.FromSeconds(2);
            });
        builder.Services.AddHttpClient("inventory-health", client =>
        {
            client.BaseAddress = inventoryAddress;
            client.Timeout = TimeSpan.FromSeconds(2);
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        builder.Services
            .AddHealthChecks()
            .AddCheck<InventoryHealth>("inventory", tags: ["ready"], timeout: TimeSpan.FromSeconds(3))
            .AddCheck(
                "self",
                () => HealthCheckResult.Healthy(),
                tags: ["live", "ready"])
            .AddCheck<AuthReadinessHealthCheck>(
                "auth",
                tags: ["ready"],
                timeout: TimeSpan.FromSeconds(2))
            .AddCheck<MonolithReadinessHealthCheck>(
                "legacy-api",
                tags: ["ready"],
                timeout: TimeSpan.FromSeconds(2));
        builder.Services
            .AddOptions<GatewayOptions>()
            .BindConfiguration(GatewayOptions.SectionName)
            .Validate(
                options => options.UpstreamBaseAddress.IsAbsoluteUri &&
                    (options.UpstreamBaseAddress.Scheme == Uri.UriSchemeHttp ||
                     options.UpstreamBaseAddress.Scheme == Uri.UriSchemeHttps),
                "Gateway:UpstreamBaseAddress must be an absolute HTTP or HTTPS URI.")
            .Validate(
                options => options.MaxRequestBodyBytes > 0,
                "Gateway:MaxRequestBodyBytes must be greater than zero.")
            .Validate(
                options => options.PublicSearchPermitLimit > 0,
                "Gateway:PublicSearchPermitLimit must be greater than zero.")
            .Validate(
                options => options.PublicSearchWindowSeconds > 0,
                "Gateway:PublicSearchWindowSeconds must be greater than zero.")
            .Validate(
                options => options.AllowedOrigins.Length > 0 &&
                    options.AllowedOrigins.All(origin =>
                        Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
                        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)),
                "Gateway:AllowedOrigins must contain absolute HTTP or HTTPS origins.")
            .ValidateOnStart();
        builder.Services
            .AddReverseProxy()
            .LoadFromMemory(routes, clusters)
            .AddTransforms(transformBuilderContext =>
            {
                transformBuilderContext.AddResponseTransform(
                    UpstreamCorsResponseTransform.ApplyAsync);
                transformBuilderContext.AddResponseTransform(context =>
                    InternalLocationResponseTransform.ApplyAsync(
                        context,
                        transformBuilderContext.Route.ClusterId switch
                        {
                            GatewayRoutes.Auth => authBaseAddress,
                            GatewayRoutes.Inventory => inventoryAddress,
                            _ => gatewayOptions.UpstreamBaseAddress
                        }));
            });

        var app = builder.Build();

        app.UseRouting();
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api/auth"))
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.CacheControl = "no-store";
                    return Task.CompletedTask;
                });
            }
            await next(context);
        });
        app.UseCors("frontend");
        app.UseMiddleware<RequestSizeLimitMiddleware>();
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseRateLimiter();
        app.UseStatusCodePages();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("live")
        }).AllowAnonymous();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("ready")
        }).AllowAnonymous();
        app.MapReverseProxy();

        app.Run();
    }
}

internal sealed class InventoryHealth(IHttpClientFactory factory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        using var client = factory.CreateClient("inventory-health");
        using var response = await client.GetAsync("/health/ready", cancellationToken);
        return response.IsSuccessStatusCode ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
    }
}
