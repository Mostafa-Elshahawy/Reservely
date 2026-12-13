using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Reservely.Security;

internal static class LocalJwt
{
    public static IServiceCollection AddLocalJwt(this IServiceCollection services, IConfiguration configuration)
    {
        var jwt = configuration.GetRequiredSection("Jwt");
        var issuer = jwt["Issuer"];
        var audience = jwt["Audience"];
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.Query != "" || uri.Fragment != "" || uri.UserInfo != "" || issuer!.EndsWith('/') ||
            string.IsNullOrWhiteSpace(audience))
            throw new InvalidOperationException("Configure Jwt:Issuer and Jwt:Audience.");
        if (!Uri.TryCreate(jwt["AuthBaseAddress"], UriKind.Absolute, out var auth) ||
            auth.Scheme is not ("http" or "https") || auth.UserInfo != "" || auth.PathAndQuery != "/" || auth.Fragment != "")
            throw new InvalidOperationException("Jwt:AuthBaseAddress must be an internal HTTP(S) origin.");

        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient("auth-keys", client =>
        {
            client.BaseAddress = auth;
            client.MaxResponseContentBufferSize = 256 * 1024;
        })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            });
        services.AddSingleton(sp => new PublicKeyCache(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("auth-keys"),
            issuer, sp.GetRequiredService<TimeProvider>()));
        services.AddHostedService(sp => sp.GetRequiredService<PublicKeyCache>());
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<PublicKeyCache, TimeProvider>((options, cache, clock) =>
            {
                options.IncludeErrorDetails = false;
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = issuer,
                    ValidAudience = audience,
                    IgnoreTrailingSlashWhenValidatingAudience = false,
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                    IssuerSigningKeyResolver = (_, _, kid, _) => cache.Resolve(kid),
                    ValidateIssuerSigningKey = true,
                    TryAllIssuerSigningKeys = false,
                    RoleClaimType = "role",
                    NameClaimType = "email",
                    ClockSkew = TimeSpan.FromSeconds(30)
                };
                options.Events.OnMessageReceived = async context =>
                {
                    if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() != null)
                    {
                        context.NoResult();
                        return;
                    }
                    var header = context.Request.Headers.Authorization.ToString();
                    if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return;
                    var value = header["Bearer ".Length..].Trim();
                    var handler = new JsonWebTokenHandler();
                    if (!handler.CanReadToken(value))
                    {
                        context.Fail("Invalid bearer.");
                        return;
                    }
                    JsonWebToken token;
                    try { token = handler.ReadJsonWebToken(value); }
                    catch (ArgumentException) { context.Fail("Invalid bearer."); return; }
                    if (token.Alg != SecurityAlgorithms.RsaSha256 || string.IsNullOrWhiteSpace(token.Kid) ||
                        !await cache.EnsureAsync(token.Kid, context.HttpContext.RequestAborted))
                        context.Fail("Unknown signing key.");
                };
                options.Events.OnTokenValidated = context =>
                {
                    var token = (JsonWebToken)context.SecurityToken;
                    if (new[] { "sub", "email", "jti", "role", "iat" }.Any(name =>
                            string.IsNullOrWhiteSpace(context.Principal!.FindFirst(name)?.Value)) ||
                        token.IssuedAt > clock.GetUtcNow().UtcDateTime.AddSeconds(30) ||
                        token.ValidTo <= token.IssuedAt || token.ValidTo - token.IssuedAt > TimeSpan.FromMinutes(10))
                        context.Fail("Invalid access token claims.");
                    return Task.CompletedTask;
                };
            });
        return services;
    }
}
