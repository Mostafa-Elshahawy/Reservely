using Reservely.Gateway.IntegrationTests.Infrastructure;
using Reservely.Security;

namespace Reservely.Gateway.IntegrationTests;

public sealed class KeyCacheTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class BadCharsetHandler() : DelegatingHandler(new HttpClientHandler())
    {
        public bool Enabled { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (Enabled) response.Content.Headers.ContentType!.CharSet = "unsupported-encoding";
            return response;
        }
    }

    [Fact]
    public async Task InvalidCharsetPreservesKeysUntilExpiryThenRecovers()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var auth = await StubUpstream.StartAsync(ct);
        var clock = new Clock();
        var handler = new BadCharsetHandler();
        using var http = new HttpClient(handler) { BaseAddress = auth.BaseAddress };
        using var cache = new PublicKeyCache(http, "https://issuer.test", clock);
        Assert.True(await cache.EnsureAsync("active", ct));

        handler.Enabled = true;
        clock.Now += TimeSpan.FromMinutes(5);
        Assert.True(await cache.EnsureAsync(null, ct));
        Assert.Single(cache.Resolve("active"));
        clock.Now += TimeSpan.FromMinutes(10);
        Assert.False(await cache.EnsureAsync(null, ct));
        Assert.Empty(cache.Resolve("active"));

        handler.Enabled = false;
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.True(await cache.EnsureAsync(null, ct));
        Assert.Single(cache.Resolve("active"));
    }

    [Fact]
    public async Task StaleKeysFailClosed()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var auth = await StubUpstream.StartAsync(ct);
        var clock = new Clock();
        using var http = new HttpClient { BaseAddress = auth.BaseAddress };
        using var cache = new PublicKeyCache(http, "https://issuer.test", clock);
        for (int i = 0; i < 20; i++)
            Assert.True(await cache.EnsureAsync("active", ct));
        Assert.Equal(1, auth.DiscoveryCount);
        clock.Now += TimeSpan.FromMinutes(1);
        var results = await Task.WhenAll(Enumerable.Range(0, 25).Select(i => cache.EnsureAsync($"unknown{i}", ct)));
        Assert.All(results, actual => Assert.False(actual));
        Assert.Equal(2, auth.DiscoveryCount);

        auth.MetadataUnavailable = true;
        clock.Now += TimeSpan.FromMinutes(5);
        Assert.True(await cache.EnsureAsync("active", ct));
        Assert.Equal(3, auth.DiscoveryCount);
        clock.Now += TimeSpan.FromMinutes(10);
        Assert.False(await cache.EnsureAsync("active", ct));
        Assert.Empty(cache.Resolve("active"));
        auth.MetadataUnavailable = false;
        auth.MetadataIssuer = "https://other.test";
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.False(await cache.EnsureAsync("active", ct));
    }
}
