using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Reservely.Auth.Domain.Entities;

namespace Reservely.Auth.Api.Security;

public sealed class AccessTokenIssuer(SigningKeyRing ring, TimeProvider clock)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(30);

    internal static bool CanIssue(User user, IReadOnlyCollection<string> roles) =>
        !string.IsNullOrWhiteSpace(user.Id) && !string.IsNullOrWhiteSpace(user.Email) &&
        roles.Count > 0 && !roles.Any(string.IsNullOrWhiteSpace);

    public string Issue(User user, IReadOnlyCollection<string> roles)
    {
        if (!CanIssue(user, roles)) throw new ArgumentException("Incomplete account claims.");
        var now = clock.GetUtcNow().UtcDateTime;
        List<Claim> claims =
        [
            new("sub", user.Id),
            new("email", user.Email!),
            new("jti", Guid.NewGuid().ToString()),
            ..roles.Select(role => new Claim("role", role))
        ];
        if (roles.Contains("Admin"))
            claims.Add(new Claim("scope", "inventory.write"));

        var jwt = new JwtSecurityToken(ring.Issuer, ring.Audience, claims, now, now + Lifetime, ring.Credentials);
        jwt.Payload["iat"] = EpochTime.GetIntDate(now);
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    internal static void ConfigureBearer(JwtBearerOptions options, SigningKeyRing ring, TimeProvider clock)
    {
        options.MapInboundClaims = false;
        options.IncludeErrorDetails = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = ring.Issuer,
            ValidAudience = ring.Audience,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            IssuerSigningKeys = ring.PublicKeys,
            ValidateIssuerSigningKey = true,
            TryAllIssuerSigningKeys = false,
            RoleClaimType = "role",
            NameClaimType = "email",
            ClockSkew = Skew,
            LifetimeValidator = (start, end, _, _) =>
            {
                var now = clock.GetUtcNow().UtcDateTime;
                return end >= now - Skew && end <= now + Lifetime + Skew &&
                       (start is null || start <= now + Skew && start < end);
            }
        };
        options.Events.OnTokenValidated = context =>
        {
            var token = (Microsoft.IdentityModel.JsonWebTokens.JsonWebToken)context.SecurityToken;
            if (new[] { "sub", "email", "jti", "role", "iat" }.Any(name =>
                    string.IsNullOrWhiteSpace(context.Principal!.FindFirst(name)?.Value)) ||
                token.IssuedAt > clock.GetUtcNow().UtcDateTime + Skew ||
                token.ValidTo <= token.IssuedAt || token.ValidTo - token.IssuedAt > Lifetime)
                context.Fail("Invalid access token claims.");
            return Task.CompletedTask;
        };
    }
}
