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
        var (routes, clusters) = GatewayRoutes.Create(gatewayOptions.UpstreamBaseAddress);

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
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .WithExposedHeaders("Retry-After", "X-Correlation-ID"));
        });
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
                        gatewayOptions.UpstreamBaseAddress));
            });

        var app = builder.Build();

        app.UseRouting();
        app.UseCors("frontend");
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
