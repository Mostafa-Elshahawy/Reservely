using System.Runtime.CompilerServices;
using System.Text.Json;
using Reservely.Contracts;
using Reservely.Search.Api.Infrastructure;

namespace Reservely.Search.Api.Features.RebuildIndex;

public sealed class InventoryExportClient(HttpClient http)
{
    private sealed record Page(JsonElement[] Items, string? NextCursor);

    public async IAsyncEnumerable<FlightSnapshotV1[]> ReadPagesAsync([EnumeratorCancellation] CancellationToken ct)
    {
        const string path = "internal/flights/export?includeDeleted=true&pageSize=100";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int last = 0;
        string? cursor = null;
        do
        {
            var url = cursor == null ? path : path + "&cursor=" + Uri.EscapeDataString(cursor);
            var page = await http.GetFromJsonAsync<Page>(url, ElasticsearchClient.Json, ct)
                ?? throw new InvalidDataException();
            cursor = page.NextCursor;
            if (page.Items.Length > 100 || cursor != null &&
                (page.Items.Length == 0 || string.IsNullOrWhiteSpace(cursor) || !seen.Add(cursor)))
                throw new InvalidDataException("Invalid export pagination.");
            var rows = new List<FlightSnapshotV1>();
            foreach (var item in page.Items)
            {
                FlightSnapshotV1 row = item.GetProperty("isDeleted").GetBoolean()
                    ? item.Deserialize<FlightTombstoneV1>(ElasticsearchClient.Json)!
                    : item.Deserialize<FlightDocumentV1>(ElasticsearchClient.Json)!;
                if (row.Id <= last) throw new InvalidDataException("Nonascending flight IDs.");
                last = row.Id;
                rows.Add(row);
            }
            if (rows.Count != 0) yield return rows.ToArray();
        } while (cursor != null);
    }
}
