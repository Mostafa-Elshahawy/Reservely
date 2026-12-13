using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Reservely.Auth.Api.Security;
using Reservely.Auth.Domain.Entities;
using Xunit;

namespace Reservely.Auth.IntegrationTests;

public sealed class SigningTests
{
    [Fact]
    public async Task RotationPublishesOnlyPublicKeys()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        using var ring = new TestKeys();
        await using var previous = new AuthFactory(connection, ring);
        await using var factory = new AuthFactory(connection, ring, "new");
        using var client = factory.CreateClient();
        var metadata = await client.GetFromJsonAsync<JsonElement>("/.well-known/openid-configuration", ct);
        Assert.Equal("https://gateway.test", metadata.GetProperty("issuer").GetString());
        Assert.Equal("https://gateway.test/.well-known/jwks.json", metadata.GetProperty("jwks_uri").GetString());
        var document = await client.GetFromJsonAsync<JsonElement>("/.well-known/jwks.json", ct);
        var keys = document.GetProperty("keys").EnumerateArray().ToArray();
        Assert.Equal(2, keys.Length);
        foreach (var jwk in keys)
        {
            Assert.False(jwk.TryGetProperty("d", out _));
            Assert.Equal(["alg", "e", "kid", "kty", "n", "use"],
                jwk.EnumerateObject().Select(p => p.Name).Order());
        }

        var published = new JsonWebKeySet(document.GetRawText()).GetSigningKeys();
        var user = new User { Id = "42", Email = "user@example.test" };
        var oldToken = previous.Services.GetRequiredService<AccessTokenIssuer>().Issue(user, ["User"]);
        var newToken = factory.Services.GetRequiredService<AccessTokenIssuer>().Issue(user, ["User", "Admin"]);

        foreach (var (kid, token) in new[] { ("old", oldToken), ("new", newToken) })
        {
            var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
            Assert.Equal(kid, jwt.Header.Kid);
            Assert.Equal("RS256", jwt.Header.Alg);
            Assert.Equal(600, jwt.Payload.Expiration - EpochTime.GetIntDate(jwt.Payload.IssuedAt));
            Assert.False(string.IsNullOrEmpty(jwt.Id));
            Assert.True((await new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler()
                .ValidateTokenAsync(token, new TokenValidationParameters
                {
                    ValidIssuer = "https://gateway.test",
                    ValidAudience = "reservely-test",
                    IssuerSigningKeys = published
                })).IsValid);
            var result = await Authenticate(factory, token);
            Assert.True(result.Succeeded);
            Assert.Equal("42", result.Principal.FindFirst("sub")?.Value);
            Assert.Equal(user.Email, result.Principal.FindFirst("email")?.Value);
            Assert.True(result.Principal.IsInRole("User"));
            Assert.Equal(kid == "new", result.Principal.IsInRole("Admin"));
            Assert.Equal(kid == "new", result.Principal.HasClaim("scope", "inventory.write"));
        }
    }

    [Fact]
    public async Task BearerRejectsInvalidSignaturesAndClaims()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        using var ring = new TestKeys();
        await using var factory = new AuthFactory(connection, ring);
        using var rsa = RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(ring.PathFor("old.pem")));
        var now = DateTime.UtcNow;
        foreach (var fault in new[] { "none", "issuer", "audience", "expired", "future", "kid", "alg",
                                     "signature", "sub", "email", "iat", "jti", "role", "long" })
        {
            var key = new RsaSecurityKey(rsa) { KeyId = fault == "kid" ? "unknown" : "old" };
            var start = now.AddMinutes(fault switch { "expired" => -12, "future" => 2, _ => 0 });
            var jwt = new JwtSecurityToken(
                fault == "issuer" ? "other" : "https://gateway.test",
                fault == "audience" ? "other" : "reservely-test",
                [new("sub", "42"), new("email", "u@example.test"), new("role", "User"), new("jti", "id")],
                start, start.AddMinutes(fault == "long" ? 11 : 10),
                new SigningCredentials(key, fault == "alg" ? "RS512" : "RS256"));
            jwt.Payload["iat"] = EpochTime.GetIntDate(start);
            jwt.Payload.Remove(fault);
            var token = new JwtSecurityTokenHandler().WriteToken(jwt);
            if (fault == "signature")
                token = token[..(token.LastIndexOf('.') + 1)] + "AAAA";
            var result = await Authenticate(factory, token);
            Assert.True(result.Succeeded == (fault == "none"), fault);
        }
    }

    private static async Task<AuthenticateResult> Authenticate(AuthFactory factory, string token)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Headers.Authorization = "Bearer " + token;
        return await context.AuthenticateAsync();
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("missing")]
    [InlineData("mismatch")]
    [InlineData("weak")]
    [InlineData("public-only")]
    [InlineData("private-in-public")]
    public async Task InvalidKeysPreventStartup(string fault)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        using var ring = new TestKeys();
        if (fault == "weak") ring.Generate("old", 1024);
        await using var factory = new AuthFactory(connection, ring);
        await using var invalid = factory.WithWebHostBuilder(builder =>
        {
            switch (fault)
            {
                case "duplicate": builder.UseSetting("Jwt:PublicKeys:1:Kid", "old"); break;
                case "missing": builder.UseSetting("Jwt:ActiveKid", "absent"); break;
                case "mismatch": builder.UseSetting("Jwt:PrivateKeyPath", ring.PathFor("new.pem")); break;
                case "public-only": builder.UseSetting("Jwt:PrivateKeyPath", ring.PathFor("old.pub")); break;
                case "private-in-public": builder.UseSetting("Jwt:PublicKeys:0:Path", ring.PathFor("old.pem")); break;
            }
        });
        Assert.Throws<InvalidOperationException>(() => invalid.CreateClient());
    }
}
