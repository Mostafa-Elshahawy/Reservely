using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Reservely.Search.Api.Domain;
using Reservely.Search.Api.Infrastructure;

namespace Reservely.Search.Api.Features.RebuildIndex;

public sealed class RebuildManifest
{
    public sealed record Entry(long Revision, bool IsDeleted, string SnapshotHash);
    private readonly ConcurrentDictionary<long, Entry> rows = new();
    public IReadOnlyDictionary<long, Entry> Rows => rows;
    private string? candidate;

    public void Start(string index) => candidate = index;

    public void Record(string index, FlightSearchDocument doc)
    {
        if (index != candidate) return;
        var entry = new Entry(doc.Revision, doc.IsDeleted, doc.SnapshotHash);
        rows.AddOrUpdate(doc.Id, entry, (_, old) =>
        {
            if (old.Revision == entry.Revision && old != entry)
                throw new InvalidDataException("Conflicting export and delivery.");
            return old.Revision > entry.Revision ? old : entry;
        });
    }
}

public sealed class IndexVerifier(ElasticsearchClient client)
{
    public async Task VerifyAsync(string candidate, RebuildManifest manifest, CancellationToken ct)
    {
        // Scan only after draining. Exact membership and kind checks also reconcile both counts.
        long last = 0;
        int count = 0;
        while (true)
        {
            var hits = await SearchAsync(candidate, new
            {
                size = 100, sort = new[] { "id" }, search_after = new[] { last },
                query = new { exists = new { field = "id" } }
            }, ct);
            foreach (var hit in hits.EnumerateArray())
            {
                var source = hit.GetProperty("_source");
                var doc = source.Deserialize<FlightSearchDocument>(ElasticsearchClient.Json)!;
                if (doc.Id <= last || hit.GetProperty("_id").GetString() != doc.Id.ToString(CultureInfo.InvariantCulture)
                    || source.GetProperty("kind").GetString() != doc.Kind ||
                    !manifest.Rows.TryGetValue(doc.Id, out var expected) ||
                    expected != new RebuildManifest.Entry(doc.Revision, doc.IsDeleted, doc.SnapshotHash))
                    throw new InvalidDataException("Flight verification failed.");
                last = doc.Id;
                count++;
            }
            if (hits.GetArrayLength() < 100) break;
        }
        if (count != manifest.Rows.Count) throw new InvalidDataException("Incomplete candidate.");

        foreach (var group in manifest.Rows.GroupBy(pair => pair.Value.IsDeleted))
        {
            var sample = group.First().Key;
            var hits = await SearchAsync(candidate, new
            {
                size = 1, query = new { @bool = new { filter = new object[]
                    { new { term = new { id = sample } }, new { term = new { isDeleted = group.Key } } } } }
            }, ct);
            if (hits.EnumerateArray().Single().GetProperty("_id").GetString() != sample.ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException("Unexpected sample result.");
        }
    }

    private async Task<JsonElement> SearchAsync(string index, object query, CancellationToken ct)
    {
        var body = (await client.SendAsync(HttpMethod.Post, $"{index}/_search?allow_partial_search_results=false", query, ct))
            .RequireSuccess();
        if (body.GetProperty("timed_out").GetBoolean() || body.GetProperty("_shards").GetProperty("failed").GetInt32() != 0)
            throw new IOException("Incomplete verification.");
        return body.GetProperty("hits").GetProperty("hits");
    }
}
