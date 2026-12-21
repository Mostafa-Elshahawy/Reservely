using Reservely.Observability;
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
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Transforms;

namespace Reservely.Gateway;

public class Program
{
    public static void Main(string[] args)
    {
        if (args is ["--probe-ready"])
        {
            Environment.ExitCode = ReadinessProbe.RunAsync().GetAwaiter().GetResult();
            return;
        }
        var builder = WebApplication.CreateBuilder(args);
        builder.AddReservelyTelemetry("reservely.gateway");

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
        var searchAddress = new Uri(builder.Configuration["Gateway:SearchBaseAddress"]!);
        var inventoryAddress = new Uri(builder.Configuration["Gateway:InventoryBaseAddress"]!);
        var development = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing");
        foreach (var address in new[] { gatewayOptions.ReservationBaseAddress, authBaseAddress, inventoryAddress, searchAddress })
        {
            if (!address.IsAbsoluteUri || address.PathAndQuery != "/" || address.UserInfo != "" || address.Fragment != "")
                throw new InvalidOperationException("Gateway upstreams must be absolute origins.");
            if (!development && address.Scheme != Uri.UriSchemeHttps)
                throw new InvalidOperationException("Production Gateway upstreams require HTTPS.");
        }
        var replicas = builder.Configuration.GetSection("Gateway:SearchReplicas").Get<string[]>() ?? [];
        var searchOrigins = new HashSet<Uri> { searchAddress };
        foreach (var value in replicas)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var replica) ||
                replica.Scheme != "https" && !(development && replica.Scheme == "http") ||
                replica.PathAndQuery != "/" || replica.UserInfo != "" || replica.Fragment != "" ||
                !searchOrigins.Add(replica))
                throw new InvalidOperationException("Search replicas require distinct, trusted upstream origins.");
        }
        var (routes, clusters) = GatewayRoutes.Create(gatewayOptions.ReservationBaseAddress,
            authBaseAddress, inventoryAddress, searchOrigins.ToArray());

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
                    .WithExposedHeaders("Location", "Retry-After", "X-Correlation-ID"));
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
            ReservationReadinessHealthCheck.HttpClientName,
            client =>
            {
                client.BaseAddress = gatewayOptions.ReservationBaseAddress;
                client.Timeout = TimeSpan.FromSeconds(2);
            }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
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
            .AddCheck<ReservationReadinessHealthCheck>(
                "reservation",
                tags: ["ready"],
                timeout: TimeSpan.FromSeconds(2));
        builder.Services
            .AddOptions<GatewayOptions>()
            .BindConfiguration(GatewayOptions.SectionName)
            .Validate(
                options => options.ReservationBaseAddress.IsAbsoluteUri &&
                    (options.ReservationBaseAddress.Scheme == Uri.UriSchemeHttp ||
                     options.ReservationBaseAddress.Scheme == Uri.UriSchemeHttps),
                "Gateway:ReservationBaseAddress must be an absolute HTTP or HTTPS URI.")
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
                transformBuilderContext.AddRequestTransform(context =>
                {
                    context.ProxyRequest.Headers.Remove("X-Inventory-Key");
                    if (transformBuilderContext.Route.ClusterId == GatewayRoutes.Search)
                    {
                        context.ProxyRequest.Headers.Remove("Authorization");
                        context.ProxyRequest.Headers.Remove("Cookie");
                    }
                    return ValueTask.CompletedTask;
                });
                transformBuilderContext.AddResponseTransform(
                    UpstreamCorsResponseTransform.ApplyAsync);
                transformBuilderContext.AddResponseTransform(context =>
                    context.ProxyResponse?.RequestMessage?.RequestUri is { } upstream
                        ? InternalLocationResponseTransform.ApplyAsync(context, upstream)
                        : ValueTask.CompletedTask);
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
        app.MapReverseProxy(proxy =>
        {
            proxy.UseSessionAffinity();
            proxy.UseLoadBalancing();
            proxy.UsePassiveHealthChecks();
            proxy.Use(async (context, next) =>
            {
                await next(context);
                if (context.GetReverseProxyFeature().Route.Config.ClusterId == GatewayRoutes.Search &&
                    context.GetForwarderErrorFeature() is not null &&
                    !context.RequestAborted.IsCancellationRequested && !context.Response.HasStarted)
                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            });
        });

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
