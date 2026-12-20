using System.Collections.Concurrent;
using Reservely.Search.Api.Domain;
using Reservely.Search.Api.Infrastructure;

namespace Reservely.Search.Api.Features.SearchFlights;

public sealed class SearchReader(IFlightIndex index, RedisSearchCache cache, TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, Lazy<Task<FlightPage>>> fills = new();

    public async Task<FlightPage> ReadAsync(FlightQuery query, CancellationToken ct)
    {
        var head = await index.ResolveAsync(ct);
        string? key;
        try { key = await cache.KeyAsync(head.Index, query).WaitAsync(ct); }
        catch (Exception ex) when (RedisSearchCache.Failed(ex)) { key = null; }

        var id = key ?? $"offline:{head.Index}:{System.Text.Json.JsonSerializer.Serialize(query)}";
        var fill = fills.GetOrAdd(id, _ => new Lazy<Task<FlightPage>>(RunAsync));
        var page = await fill.Value.WaitAsync(ct);
        // Each waiter can resume after the fill itself completed, including the single retry.
        var cutoff = clock.GetUtcNow().AddHours(4);
        if (page.Items.Any(hit => hit.DepartureUtc <= cutoff))
            throw new TimeoutException("Flight offers expired while reading the page.");
        return page;

        async Task<FlightPage> RunAsync()
        {
            try { return await FillAsync(head, query, key); }
            finally { fills.TryRemove(id, out _); }
        }
    }

    private async Task<FlightPage> FillAsync(ProjectionHead head, FlightQuery query, string? key)
    {
        if (key != null)
        {
            try
            {
                var hit = await cache.GetAsync(key);
                if (hit?.ExpiresUtc > clock.GetUtcNow())
                {
                    SearchMetrics.Hits.Add(1);
                    return hit.Page;
                }
                SearchMetrics.Misses.Add(1);
            }
            catch (Exception ex) when (RedisSearchCache.Failed(ex)) { key = null; }
        }

        // Elasticsearch enforces a read budget independent of any individual waiter.
        var start = clock.GetUtcNow();
        var page = await index.SearchAsync(head, query, start, CancellationToken.None);
        var expires = page.Items.Select(x => x.DepartureUtc.AddHours(-4)).Append(start.AddSeconds(30)).Min();
        if (key != null)
        {
            try
            {
                if (key == await cache.KeyAsync(head.Index, query))
                {
                    var ttl = expires - clock.GetUtcNow();
                    if (ttl >= TimeSpan.FromMilliseconds(1))
                        await cache.PutAsync(key, new(page, expires), ttl);
                }
            }
            catch (Exception ex) when (RedisSearchCache.Failed(ex)) { key = null; }
        }

        if (expires <= clock.GetUtcNow())
            page = await index.SearchAsync(head, query, clock.GetUtcNow(), CancellationToken.None);
        if (key != null) return page;
        SearchMetrics.Bypasses.Add(1);
        return page with { CacheDegraded = true };
    }
}
