using Microsoft.IdentityModel.Tokens;
using Reservely.Auth.Api.Security;

namespace Reservely.Auth.Api.Features;

internal static class Discovery
{
    public static void MapDiscovery(this WebApplication app, SigningKeyRing ring)
    {
        app.MapGet("/.well-known/openid-configuration", () => new
        {
            issuer = ring.Issuer,
            jwks_uri = $"{ring.Issuer}/.well-known/jwks.json"
        }).AllowAnonymous();

        var keys = ring.PublicKeys.Select(key => new
        {
            kid = key.KeyId,
            alg = SecurityAlgorithms.RsaSha256,
            use = "sig",
            kty = "RSA",
            n = Base64UrlEncoder.Encode(key.Parameters.Modulus!),
            e = Base64UrlEncoder.Encode(key.Parameters.Exponent!)
        }).ToArray();
        app.MapGet("/.well-known/jwks.json", () => new { keys }).AllowAnonymous();
    }
}
