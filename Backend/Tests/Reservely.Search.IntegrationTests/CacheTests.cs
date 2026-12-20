using Reservely.Search.Api.Domain;
using Reservely.Search.Api.Features.SearchFlights;
using Reservely.Search.Api.Infrastructure;
using Xunit;

namespace Reservely.Search.IntegrationTests;

internal sealed class SearchFixture : TimeProvider, IFlightIndex, IRedisStrings
{
    public DateTimeOffset Now = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
    public readonly Dictionary<string, string> Values = [];
    public bool Offline, Unavailable, SearchFailed;
    public int Reads, Searches;
    public string Generation = "a";
    public TaskCompletionSource? Gate, RedisGate;
    public DateTimeOffset? Departure;
    public Action? AfterSearch;

    public Task<string?> GetAsync(string key) =>
        Offline ? throw new TimeoutException() : Task.FromResult(Values.GetValueOrDefault(key));

    public Task SetAsync(string key, string value, TimeSpan ttl, bool onlyNew)
    {
        if (RedisGate != null) return RedisGate.Task;
        if (Offline) throw new TimeoutException();
        if (!onlyNew || !Values.ContainsKey(key)) Values[key] = value;
        return Task.CompletedTask;
    }

    public Task<ProjectionHead> ResolveAsync(CancellationToken ct)
    {
        Reads++;
        if (Unavailable) throw new HttpRequestException();
        return Task.FromResult(new ProjectionHead(Generation, Now));
    }

    public async Task<FlightPage> SearchAsync(ProjectionHead head, FlightQuery query, DateTimeOffset now, CancellationToken ct)
    {
        Searches++;
        if (SearchFailed) throw new HttpRequestException();
        if (Gate != null) await Gate.Task.WaitAsync(ct);
        FlightHit[] hits = Departure is {} d && d > now.AddHours(4)
            ? [new(1, 1, head.Index, "AB", "X", "Y", d, d.AddHours(2), [new(0, 1, "12.00")])] : [];
        AfterSearch?.Invoke();
        return new(hits, 1, 20, false, head.ProjectionAsOfUtc, false);
    }

    public Task<CityHit[]> SuggestAsync(CityQuery query, CancellationToken ct)
    {
        Reads++;
        return Task.FromResult(new[] { Place.From("Egypt", "Cairo").Localize(query.Lang) });
    }
}

public class CacheTests
{
    private readonly SearchFixture f = new();
    private static readonly FlightQuery Q = new("x", "y", new(2026,12,20), 1, null, null, null, "departure", 1, 20);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CancelledLeaderDoesNotCancelNineOtherWaiters()
    {
        using var cancel = new CancellationTokenSource();
        var reader = new SearchReader(f, new RedisSearchCache(f), f);
        f.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var leader = reader.ReadAsync(Q, cancel.Token);
        var others = Enumerable.Range(1,9).Select(_ => reader.ReadAsync(Q, Ct)).ToArray();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leader);
        f.Gate.SetResult();
        await Task.WhenAll(others);
        Assert.Equal(1, f.Searches);
        Assert.Equal(10, f.Reads);
    }

    [Fact]
    public async Task AliasSwitchAndCutoffCannotReuseOldOffers()
    {
        var reader = new SearchReader(f, new RedisSearchCache(f), f);
        f.Departure = f.Now.AddHours(4).AddSeconds(2);
        var first = await reader.ReadAsync(Q, Ct);
        f.Now = f.Now.AddSeconds(1);
        Assert.Equal(first.ProjectionAsOfUtc, (await reader.ReadAsync(Q, Ct)).ProjectionAsOfUtc);
        f.Generation = "b";
        Assert.Equal("b", Assert.Single((await reader.ReadAsync(Q, Ct)).Items).Airline);
        f.Now = f.Now.AddSeconds(1);
        Assert.Empty((await reader.ReadAsync(Q, Ct)).Items);
        Assert.Equal(3, f.Searches);
    }

    [Fact]
    public async Task InvalidatedFillIsDiscardedAndBothDatesRotate()
    {
        var cache = new RedisSearchCache(f);
        var reader = new SearchReader(f, cache, f);
        var next = Q with { Date = Q.Date.AddDays(1) };
        await reader.ReadAsync(next, Ct);
        f.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = reader.ReadAsync(Q, Ct);
        await cache.InvalidateAsync("a", new("x","y",Q.Date), new("x","y",next.Date), Ct);
        f.Gate.SetResult();
        await pending;
        await reader.ReadAsync(next, Ct);
        await reader.ReadAsync(Q, Ct);
        Assert.Equal(4, f.Searches);
    }

    [Fact]
    public async Task OutageBypassesAndNamespaceRecoversWithoutAnotherEvent()
    {
        var cache = new RedisSearchCache(f);
        var reader = new SearchReader(f, cache, f);
        await reader.ReadAsync(Q, Ct);
        f.Offline = true;
        await cache.InvalidateAsync("a", null, new("x","y",Q.Date), Ct);
        Assert.True((await reader.ReadAsync(Q, Ct)).CacheDegraded);
        f.Offline = false;
        await cache.RecoverAsync(Ct);
        Assert.False((await reader.ReadAsync(Q, Ct)).CacheDegraded);
        Assert.Equal(3, f.Searches);
    }

    [Fact]
    public async Task FailedSearchCanRetryAndEmptyPageExpiresAfterThirtySeconds()
    {
        var reader = new SearchReader(f, new RedisSearchCache(f), f);
        f.SearchFailed = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => reader.ReadAsync(Q, Ct));
        f.SearchFailed = false;
        await reader.ReadAsync(Q, Ct);
        f.Now = f.Now.AddSeconds(29);
        await reader.ReadAsync(Q, Ct);
        Assert.Equal(2, f.Searches);
        f.Now = f.Now.AddSeconds(1);
        await reader.ReadAsync(Q, Ct);
        Assert.Equal(3, f.Searches);
    }

    [Fact]
    public async Task CrossingCutoffDuringFillRequeriesBeforeReturning()
    {
        var reader = new SearchReader(f, new RedisSearchCache(f), f);
        f.Departure = f.Now.AddHours(4).AddSeconds(2);
        f.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = reader.ReadAsync(Q, Ct);
        f.Now = f.Now.AddSeconds(2);
        f.Gate.SetResult();
        Assert.Empty((await pending).Items);
        Assert.Equal(2, f.Searches);
    }

    [Fact]
    public async Task StalledRedisDoesNotHoldProjectionOrQueueSubsequentWrites()
    {
        var cache = new RedisSearchCache(f);
        f.RedisGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await cache.InvalidateAsync("a", null, new("x", "y", Q.Date), Ct)
            .WaitAsync(TimeSpan.FromSeconds(1), Ct);
        Assert.True(cache.InvalidateAsync("a", null, new("x", "y", Q.Date), Ct).IsCompletedSuccessfully);
        f.RedisGate.SetResult();
    }
}
