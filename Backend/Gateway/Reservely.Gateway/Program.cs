using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Reservely.Gateway.Configuration;
using Reservely.Gateway.Health;
using Reservely.Gateway.Middleware;
using Reservely.Gateway.RateLimiting;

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
        var (routes, clusters) = GatewayRoutes.Create(gatewayOptions.UpstreamBaseAddress);

        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = gatewayOptions.MaxRequestBodyBytes;
        });
        builder.Services.AddProblemDetails();
        builder.Services.AddRateLimiter(options =>
        {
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
                context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = Math
                        .Ceiling(retryAfter.TotalSeconds)
                        .ToString(CultureInfo.InvariantCulture);
                }

                var problemDetailsService = context.HttpContext.RequestServices
                    .GetRequiredService<IProblemDetailsService>();
                await problemDetailsService.WriteAsync(new ProblemDetailsContext
                {
                    HttpContext = context.HttpContext,
                    ProblemDetails = new ProblemDetails
                    {
                        Status = StatusCodes.Status429TooManyRequests,
                        Title = "Too many requests"
                    }
                });
            };
        });
        builder.Services.AddHttpClient(
            MonolithReadinessHealthCheck.HttpClientName,
            client =>
            {
                client.BaseAddress = gatewayOptions.UpstreamBaseAddress;
                client.Timeout = TimeSpan.FromSeconds(2);
            });
        builder.Services
            .AddHealthChecks()
            .AddCheck(
                "self",
                () => HealthCheckResult.Healthy(),
                tags: ["live", "ready"])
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
            .ValidateOnStart();
        builder.Services.AddReverseProxy().LoadFromMemory(routes, clusters);

        var app = builder.Build();

        app.UseRouting();
        app.UseMiddleware<RequestSizeLimitMiddleware>();
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseRateLimiter();
        app.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("live")
        });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("ready")
        });
        app.MapReverseProxy();

        app.Run();
    }
}
