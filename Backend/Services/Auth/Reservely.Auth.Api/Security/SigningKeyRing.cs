using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace Reservely.Auth.Api.Security;

public sealed class SigningKeyRing : IDisposable
{
    private readonly RSA signer;
    public string Issuer { get; }
    public string Audience { get; }
    public SigningCredentials Credentials { get; }
    public IReadOnlyCollection<RsaSecurityKey> PublicKeys { get; }

    public SigningKeyRing(IConfiguration configuration)
    {
        var jwt = configuration.GetRequiredSection("Jwt");
        Issuer = Required(jwt, "Issuer");
        Audience = Required(jwt, "Audience");
        if (!Uri.TryCreate(Issuer, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.Query != "" || uri.Fragment != "" ||
            uri.UserInfo != "" || Issuer.EndsWith('/'))
            throw new InvalidOperationException("Jwt:Issuer must be an HTTP(S) URL without a trailing slash.");

        var active = Required(jwt, "ActiveKid");
        var keys = new Dictionary<string, RsaSecurityKey>(StringComparer.Ordinal);
        foreach (var entry in jwt.GetSection("PublicKeys").GetChildren())
        {
            var kid = Required(entry, "Kid");
            using var rsa = RSA.Create();
            var pem = File.ReadAllText(Required(entry, "Path"));
            if (pem.Contains("PRIVATE KEY", StringComparison.Ordinal))
                throw new InvalidOperationException("Public key files cannot contain private keys.");
            rsa.ImportFromPem(pem);
            if (rsa.KeySize < 2048 || !keys.TryAdd(kid, new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = kid }))
                throw new InvalidOperationException("JWT keys require unique IDs and at least 2048 bits.");
        }
        PublicKeys = keys.Values;
        if (!keys.TryGetValue(active, out var matchingKey))
            throw new InvalidOperationException("Jwt:ActiveKid must identify a published key.");

        signer = RSA.Create();
        try
        {
            var pem = File.ReadAllText(Required(jwt, "PrivateKeyPath"));
            if (!pem.Contains("PRIVATE KEY", StringComparison.Ordinal))
                throw new InvalidOperationException("A private RSA signing key is required.");
            signer.ImportFromPem(pem);
            using var verifier = RSA.Create(matchingKey.Parameters);
            var proof = signer.SignData("startup"u8, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            if (!verifier.VerifyData("startup"u8, proof, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new InvalidOperationException("Active JWT key pair does not match.");
            Credentials = new SigningCredentials(new RsaSecurityKey(signer) { KeyId = active }, SecurityAlgorithms.RsaSha256)
            {
                CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false }
            };
        }
        catch
        {
            signer.Dispose();
            throw;
        }
    }

    private static string Required(IConfigurationSection section, string name) =>
        !string.IsNullOrWhiteSpace(section[name]) ? section[name]! :
            throw new InvalidOperationException($"{section.Path}:{name} is required.");

    public void Dispose() => signer.Dispose();
}
