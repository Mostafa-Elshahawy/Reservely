using System.Net;
using System.Text.Json;
using Reservely.Search.Api.Domain;

namespace Reservely.Search.Api.Infrastructure;

internal sealed class DocumentRejectedException : Exception;

public sealed record Stored<T>(T Source, long Sequence, long Term);

public sealed class ProjectionStore(ElasticsearchClient client)
{
    public async Task<Stored<T>?> ReadAsync<T>(string index, string id, CancellationToken ct, bool visible = false)
        where T : class
    {
        var response = await client.SendAsync(HttpMethod.Get,
            $"{index}/_doc/{id}" + (visible ? "?realtime=false" : ""), null, ct);
        if (response.Status == HttpStatusCode.NotFound && response.Body.ValueKind == JsonValueKind.Object &&
            response.Body.TryGetProperty("found", out var found) && !found.GetBoolean()) return null;

        var body = response.RequireSuccess();
        return new(body.GetProperty("_source").Deserialize<T>(ElasticsearchClient.Json)
                ?? throw new InvalidDataException("Missing projection source."),
            body.GetProperty("_seq_no").GetInt64(), body.GetProperty("_primary_term").GetInt64());
    }

    public async Task<bool> PutAsync<T>(string index, string id, T source, Stored<T>? previous, CancellationToken ct)
    {
        var guard = previous == null ? "op_type=create" :
            $"if_seq_no={previous.Sequence}&if_primary_term={previous.Term}";
        var response = await client.SendAsync(HttpMethod.Put,
            $"{index}/_doc/{id}?{guard}&refresh=wait_for", source, ct);
        if (response.Status == HttpStatusCode.Conflict) return false;
        if (source is FlightSearchDocument && IsDocumentRejection(response))
            throw new DocumentRejectedException();
        if (response.RequireSuccess().GetProperty("_shards").GetProperty("failed").GetInt32() != 0)
            throw new IOException("Partial projection write.");
        return true;
    }

    private static bool IsDocumentRejection(ElasticsearchResponse response)
    {
        if (response.Status is HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.UnprocessableEntity)
            return true;
        return response.Status == HttpStatusCode.BadRequest && response.Body.ValueKind == JsonValueKind.Object &&
            response.Body.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
            error.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
            type.GetString() is "document_parsing_exception" or "mapper_parsing_exception" or "document_too_large_exception";
    }

    public async Task AdvanceAsync(string index, DateTimeOffset applied, CancellationToken ct)
    {
        const string id = ElasticsearchClient.ControlId;
        for (int attempt = 0; attempt <= 5; attempt++)
        {
            var previous = await ReadAsync<ProjectionControl>(index, id, ct);
            if (previous?.Source.ProjectionAsOfUtc >= applied ||
                await PutAsync(index, id, new ProjectionControl(applied), previous, ct)) return;
        }
        throw new IOException("Projection metadata contention.");
    }
}
