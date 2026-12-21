using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Reservely.Gateway.IntegrationTests.Infrastructure;

public sealed class StubUpstream : IAsyncDisposable
{
    private readonly WebApplication _application;
    private int _isReady = 1;
    private int _requestCount;
    private int _discoveryCount;
    private static readonly RsaSecurityKey Key = new(RSA.Create(2048)) { KeyId = "active" };
    public int DiscoveryCount => Volatile.Read(ref _discoveryCount);
    public bool MetadataUnavailable { get; set; }
    public string MetadataIssuer { get; set; } = "https://issuer.test";

    public static System.Net.Http.Headers.AuthenticationHeaderValue Bearer(string role, bool expired = false, string subject = "abc", bool write = false, bool dual = false)
    {
        var now = DateTime.UtcNow.AddHours(expired ? -1 : 0);
        Claim[] claims = [new("sub", subject), new("email", "a@example.test"), new("role", role), new("jti", "id")];
        if (dual) claims = [.. claims, new("role", "Admin")];
        if (write) claims = [.. claims, new("scope", "inventory.write")];
        var jwt = new JwtSecurityToken("https://issuer.test", "test", claims, now, now.AddMinutes(10),
            new SigningCredentials(Key, SecurityAlgorithms.RsaSha256));
        jwt.Payload["iat"] = EpochTime.GetIntDate(now);
        return new("Bearer", new JwtSecurityTokenHandler().WriteToken(jwt));
    }

    private StubUpstream(WebApplication application, Uri baseAddress)
    {
        _application = application;
        BaseAddress = baseAddress;
    }

    public Uri BaseAddress { get; }

    public int RequestCount => Volatile.Read(ref _requestCount);

    public bool IsReady
    {
        get => Volatile.Read(ref _isReady) == 1;
        set => Volatile.Write(ref _isReady, value ? 1 : 0);
    }

    public string? CreatedLocationPath { get; set; }
    public string? GetLocationPath { get; set; }

    public bool AddWildcardCorsHeader { get; set; }
    public string? TraceParent { get; private set; }
    public string? Baggage { get; private set; }
    public string? CorrelationContext { get; private set; }

    public static async Task<StubUpstream> StartAsync(CancellationToken cancellationToken)
    {
        // Generate the fixture key before clients start their bounded discovery requests.
        var publicKey = Key.Rsa.ExportParameters(false);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var application = builder.Build();
        StubUpstream? upstream = null;

        application.MapGet("/.well-known/openid-configuration", () =>
        {
            Interlocked.Increment(ref upstream!._discoveryCount);
            return upstream.MetadataUnavailable ? Results.StatusCode(503) : Results.Json(new
            {
                issuer = upstream.MetadataIssuer,
                jwks_uri = upstream.MetadataIssuer + "/.well-known/jwks.json"
            });
        });
        application.MapGet("/.well-known/jwks.json", () =>
        {
            return new { keys = new[] { new { kid = Key.KeyId, kty = "RSA", alg = "RS256", use = "sig",
                n = Base64UrlEncoder.Encode(publicKey.Modulus!), e = Base64UrlEncoder.Encode(publicKey.Exponent!) } } };
        });

        application.MapGet("/health/ready", context =>
        {
            Interlocked.Increment(ref upstream!._requestCount);
            context.Response.StatusCode = upstream.IsReady
                ? StatusCodes.Status200OK
                : StatusCodes.Status503ServiceUnavailable;
            return Task.CompletedTask;
        });

        application.Map("/{**path}", async context =>
        {
            Interlocked.Increment(ref upstream!._requestCount);
            if (upstream.AddWildcardCorsHeader)
            {
                context.Response.Headers.AccessControlAllowOrigin = "*";
                context.Response.Headers.AccessControlAllowCredentials = "true";
                context.Response.Headers.AccessControlExposeHeaders = "X-Upstream";
            }

            if (upstream.GetLocationPath is not null && HttpMethods.IsGet(context.Request.Method))
                context.Response.Headers.Location = new Uri(upstream.BaseAddress, upstream.GetLocationPath).ToString();

            if (upstream.CreatedLocationPath is not null &&
                HttpMethods.IsPost(context.Request.Method))
            {
                context.Response.StatusCode = StatusCodes.Status201Created;
                context.Response.Headers.Location = new Uri(
                    upstream.BaseAddress,
                    upstream.CreatedLocationPath).ToString();
                return;
            }

            upstream.TraceParent = context.Request.Headers["traceparent"].ToString();
            upstream.Baggage = context.Request.Headers["baggage"].ToString();
            upstream.CorrelationContext = context.Request.Headers["Correlation-Context"].ToString();
            await context.Response.WriteAsJsonAsync(new UpstreamRequest(
                context.Request.Method,
                context.Request.Path.Value ?? string.Empty,
                context.Request.QueryString.Value ?? string.Empty,
                context.Request.Headers["X-Correlation-ID"].ToString(),
                context.Request.Headers.Authorization.ToString(),
                context.Request.Headers.Cookie.ToString(),
                context.Request.Headers["X-Inventory-Key"].ToString()),
                cancellationToken: context.RequestAborted);
        });

        await application.StartAsync(cancellationToken);

        var addresses = application.Services
            .GetRequiredService<IServer>()
            .Features
            .Get<IServerAddressesFeature>()
            ?.Addresses;
        var address = addresses?.Single()
            ?? throw new InvalidOperationException("The upstream server did not publish an address.");

        upstream = new StubUpstream(application, new Uri(address));
        return upstream;
    }

    public async ValueTask DisposeAsync()
    {
        await _application.StopAsync();
        await _application.DisposeAsync();
    }
}

public sealed record UpstreamRequest(
    string Method,
    string Path,
    string QueryString,
    string CorrelationId,
    string Authorization,
    string Cookie, string InventoryKey);
