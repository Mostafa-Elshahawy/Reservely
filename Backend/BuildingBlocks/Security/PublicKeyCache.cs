using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;

namespace Reservely.Security;

internal sealed class PublicKeyCache(HttpClient http, string issuer, TimeProvider clock) : BackgroundService
{
    private static readonly TimeSpan Refresh = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan Retry = TimeSpan.FromMinutes(1);
    private readonly SemaphoreSlim gate = new(1);
    private DateTimeOffset nextAttempt;
    private volatile Snapshot? current;

    private sealed record Snapshot(DateTimeOffset Loaded, Dictionary<string, SecurityKey> Keys);

    public IEnumerable<SecurityKey> Resolve(string? kid)
    {
        var snapshot = current;
        return kid != null && snapshot != null && clock.GetUtcNow() - snapshot.Loaded < MaxAge &&
            snapshot.Keys.TryGetValue(kid, out var key) ? [key] : [];
    }

    // A null kid is a readiness or scheduled refresh check.
    public async Task<bool> EnsureAsync(string? kid, CancellationToken cancellationToken)
    {
        if (Fresh(kid)) return true;
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (Fresh(kid)) return true;
            if (clock.GetUtcNow() >= nextAttempt)
            {
                nextAttempt = clock.GetUtcNow() + Retry;
                // One disconnected caller must not cancel the shared refresh for other requests.
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    var keys = await FetchAsync(timeout.Token);
                    current = new Snapshot(clock.GetUtcNow(), keys);
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or
                    JsonException or CryptographicException or FormatException or ArgumentException or InvalidDataException or
                    InvalidOperationException { InnerException: ArgumentException }) // Unsupported HTTP charset.
                {
                    // Preserve the last verified snapshot only until its original hard deadline.
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
            return current is { } snapshot && clock.GetUtcNow() - snapshot.Loaded < MaxAge &&
                (kid == null || snapshot.Keys.ContainsKey(kid));
        }
        finally
        {
            gate.Release();
        }
    }

    private bool Fresh(string? kid) =>
        current is { } snapshot && clock.GetUtcNow() - snapshot.Loaded < Refresh &&
        (kid == null || snapshot.Keys.ContainsKey(kid));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await EnsureAsync(null, stoppingToken);
            await Task.Delay(Retry, clock, stoppingToken);
        }
    }

    private sealed record Discovery(string issuer, string jwks_uri);
    private sealed record KeySet(PublicKey?[]? keys);
    private sealed record PublicKey(string kid, string kty, string alg, string use, string n, string e);

    private async Task<Dictionary<string, SecurityKey>> FetchAsync(CancellationToken ct)
    {
        const string path = "/.well-known/jwks.json";
        var metadata = await http.GetFromJsonAsync<Discovery>("/.well-known/openid-configuration", ct);
        if (metadata?.issuer != issuer || metadata.jwks_uri != issuer + path)
            throw new InvalidDataException("Unexpected Auth metadata.");

        // Only contact the configured internal origin, never the public discovery URL.
        var ring = await http.GetFromJsonAsync<KeySet>(path, ct);
        if (ring?.keys is not { Length: > 0 } keys) throw new InvalidDataException("Missing keys.");
        var result = new Dictionary<string, SecurityKey>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (key is not { kty: "RSA", alg: "RS256", use: "sig" } || string.IsNullOrWhiteSpace(key.kid) ||
                string.IsNullOrEmpty(key.n) || string.IsNullOrEmpty(key.e))
                throw new InvalidDataException("Invalid signing key.");
            using var rsa = RSA.Create(new RSAParameters
            {
                Modulus = Base64UrlEncoder.DecodeBytes(key.n),
                Exponent = Base64UrlEncoder.DecodeBytes(key.e)
            });
            if (rsa.KeySize < 2048 || !result.TryAdd(key.kid, new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = key.kid }))
                throw new InvalidDataException("Invalid RSA key size or duplicate key ID.");
        }
        return result;
    }
}
