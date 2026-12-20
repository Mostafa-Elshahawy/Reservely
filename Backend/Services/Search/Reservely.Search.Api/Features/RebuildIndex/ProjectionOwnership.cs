using Reservely.Search.Api.Infrastructure;

namespace Reservely.Search.Api.Features.RebuildIndex;

public sealed class ProjectionOwnership(ElasticsearchClient client)
{
    private const string Path = "reservely-search-coordination/_doc/owner";

    public async Task<Owner> AcquireAsync(CancellationToken ct)
    {
        var body = (await client.SendAsync(HttpMethod.Put, Path + "?op_type=create",
            new { operationId = Guid.NewGuid(), startedUtc = DateTimeOffset.UtcNow }, ct)).RequireSuccess();
        if (body.GetProperty("_shards").GetProperty("failed").GetInt32() != 0)
            throw new IOException("Partial ownership write.");
        return new Owner(client, body.GetProperty("_seq_no").GetInt64(), body.GetProperty("_primary_term").GetInt64());
    }

    // The sequence and primary term identify this exact creation, including after a manual recovery.
    public sealed class Owner(ElasticsearchClient client, long sequence, long term) : IAsyncDisposable
    {
        public bool SwapPending { get; set; }

        public async ValueTask DisposeAsync()
        {
            // An unresolved request can publish after we observe the old alias.
            if (SwapPending) return;
            (await client.SendAsync(HttpMethod.Delete, $"{Path}?if_seq_no={sequence}&if_primary_term={term}",
                null, CancellationToken.None)).RequireSuccess();
        }
    }
}
