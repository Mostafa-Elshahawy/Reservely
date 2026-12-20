using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Reservely.Search.Api.Domain;
using Reservely.Search.Api.Features.IndexFlight;
using Reservely.Search.Api.Features.SearchFlights;
using StackExchange.Redis;

namespace Reservely.Search.Api.Infrastructure;

public interface IRedisStrings
{
    Task<string?> GetAsync(string key);
    Task SetAsync(string key, string value, TimeSpan ttl, bool onlyNew);
}

internal sealed class RedisStrings(IConfiguration configuration) : IRedisStrings, IAsyncDisposable
{
    private readonly Lock sync = new();
    private Task<ConnectionMultiplexer>? connection;

    private Task<ConnectionMultiplexer> ConnectAsync()
    {
        lock (sync)
        {
            if (connection is null or { IsFaulted: true })
            {
                var options = ConfigurationOptions.Parse(configuration["Search:Redis"]!);
                options.AbortOnConnectFail = false;
                options.BacklogPolicy = BacklogPolicy.FailFast;
                options.AsyncTimeout = 150;
                connection = ConnectionMultiplexer.ConnectAsync(options);
            }
            return connection.WaitAsync(TimeSpan.FromMilliseconds(150));
        }
    }

    public async Task<string?> GetAsync(string key) =>
        await (await ConnectAsync()).GetDatabase().StringGetAsync(key);

    public async Task SetAsync(string key, string value, TimeSpan ttl, bool onlyNew) =>
        await (await ConnectAsync()).GetDatabase().StringSetAsync(key, value, ttl,
            onlyNew ? When.NotExists : When.Always);

    public async ValueTask DisposeAsync()
    {
        if (connection is null) return;
        try { await (await connection).DisposeAsync(); }
        catch (RedisException) { }
    }
}

public sealed record CachedPage(FlightPage Page, DateTimeOffset ExpiresUtc);

public sealed class RedisSearchCache(IRedisStrings store) : IProjectionInvalidator
{
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan Retention = TimeSpan.FromDays(1);
    private readonly ConcurrentDictionary<string, Guid> pending = new();

    private static string Prefix(string generation) => $"search:v1:{generation}";
    private static string RouteKey(string generation, RouteDate route) =>
        FormattableString.Invariant($"{Prefix(generation)}:{route.From}:{route.To}:{route.Date:yyyyMMdd}");

    private Task RotateAsync(string key, bool onlyNew = false) =>
        store.SetAsync(key, Guid.NewGuid().ToString("N"), Retention, onlyNew).WaitAsync(Budget);

    private async Task<string> TokenAsync(string key)
    {
        if (await store.GetAsync(key).WaitAsync(Budget) is {} value) return value;
        await RotateAsync(key, onlyNew: true);
        return await store.GetAsync(key).WaitAsync(Budget) ?? throw new IOException("Missing Redis token.");
    }

    public async Task<string> KeyAsync(string generation, FlightQuery query)
    {
        var ns = await TokenAsync(Prefix(generation));
        var version = await TokenAsync(RouteKey(generation, new(query.From, query.To, query.Date)));
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(query));
        return $"{Prefix(generation)}:{ns}:{version}:{Convert.ToHexString(hash)}";
    }

    public async Task<CachedPage?> GetAsync(string key)
    {
        var json = await store.GetAsync(key).WaitAsync(Budget);
        return json is null ? null : JsonSerializer.Deserialize<CachedPage>(json, ElasticsearchClient.Json);
    }

    public Task PutAsync(string key, CachedPage page, TimeSpan ttl) =>
        store.SetAsync(key, JsonSerializer.Serialize(page, ElasticsearchClient.Json), ttl, false).WaitAsync(Budget);

    public async Task InvalidateAsync(string generation, RouteDate? previous, RouteDate? current, CancellationToken ct)
    {
        if (pending.ContainsKey(generation))
        {
            // Retain a newer marker if a background rotation is already in flight.
            pending[generation] = Guid.NewGuid();
            return;
        }
        try
        {
            await Task.WhenAll(new[] { previous, current }.OfType<RouteDate>().Distinct()
                .Select(route => RotateAsync(RouteKey(generation, route))));
        }
        catch (Exception ex) when (Failed(ex))
        {
            pending[generation] = Guid.NewGuid();
        }
    }

    public async Task RecoverAsync(CancellationToken ct)
    {
        foreach (var entry in pending)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await RotateAsync(Prefix(entry.Key));
                pending.TryRemove(entry);
            }
            catch (Exception ex) when (Failed(ex)) { }
        }
    }

    internal static bool Failed(Exception ex)
    {
        if (ex is not (RedisException or TimeoutException or IOException or JsonException)) return false;
        SearchMetrics.CacheFailures.Add(1);
        return true;
    }
}

internal sealed class RedisRecovery(RedisSearchCache cache) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await cache.RecoverAsync(stoppingToken);
    }
}
