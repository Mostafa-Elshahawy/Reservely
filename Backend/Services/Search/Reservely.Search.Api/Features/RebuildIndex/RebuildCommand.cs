using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Reservely.Contracts;
using Reservely.Messaging;
using Reservely.Messaging.RabbitMq;
using Reservely.Search.Api.Features.IndexFlight;
using Reservely.Search.Api.Infrastructure;

namespace Reservely.Search.Api.Features.RebuildIndex;

public interface IQueueProbe
{
    Task<(uint Ready, uint Consumers)> InspectAsync(CancellationToken ct);
    Task<uint> DeadLettersAsync(CancellationToken ct);
}

public sealed class QueueProbe : IQueueProbe
{
    public delegate Task<(uint Ready, uint Consumers)> Inspect(BrokerOptions credentials, string queue, CancellationToken ct);
    private readonly BrokerOptions source;
    private readonly BrokerOptions quarantine;
    private readonly Inspect inspect;

    public QueueProbe(BrokerOptions source, BrokerOptions quarantine, Inspect inspect)
    {
        static string Username(Uri uri) => Uri.UnescapeDataString(uri.UserInfo.Split(':')[0]);
        var a = source.Uri;
        var b = quarantine.Uri;
        if (a.Scheme != b.Scheme || a.IdnHost != b.IdnHost || a.Port != b.Port ||
            Uri.UnescapeDataString(a.AbsolutePath) != Uri.UnescapeDataString(b.AbsolutePath) ||
            Username(a) == Username(b))
            throw new ArgumentException("Configure a separate quarantine verifier on the same broker and vhost.");
        this.source = source;
        this.quarantine = quarantine;
        this.inspect = inspect;
    }

    public Task<(uint Ready, uint Consumers)> InspectAsync(CancellationToken ct) =>
        inspect(source, FlightInbox.Queue, ct);

    public async Task<uint> DeadLettersAsync(CancellationToken ct)
    {
        var state = await inspect(quarantine, FlightInbox.Queue + ".dead", ct);
        if (state.Consumers != 0) throw new IOException("Quarantine queue is in use.");
        return state.Ready;
    }
}

public sealed class RebuildCommand(ElasticsearchClient client, ProjectionOwnership ownership,
    IProjectionSubscription subscription, IQueueProbe queue, InventoryExportClient inventory,
    ProjectionWriter writer, IndexVerifier verifier, RebuildManifest manifest, ProjectionStore store,
    IConfiguration config, TimeProvider clock, ILogger<RebuildCommand> log)
{
    private const string Alias = ElasticsearchClient.Alias;

    public async Task<int> RunAsync(CancellationToken ct)
    {
        try
        {
            // Binding and dispatcher checks require operator privileges outside this process.
            if (!config.GetValue<bool>("Search:PreflightVerified"))
                throw new InvalidOperationException("Missing operator preflight.");
            await using var owner = await ownership.AcquireAsync(ct);
            if ((await queue.InspectAsync(ct)).Consumers != 0) throw new IOException("Queue is in use.");
            var deadLetters = await queue.DeadLettersAsync(ct);
            var old = await ResolveAliasAsync(ct);
            var candidate = $"{Alias}-{Guid.NewGuid():N}";
            var mapping = ElasticsearchFlightIndex.Mapping(config.GetValue<int>("Search:Replicas"));
            var created = (await client.SendAsync(HttpMethod.Put, candidate, mapping, ct)).RequireSuccess();
            if (!created.GetProperty("acknowledged").GetBoolean() || !created.GetProperty("shards_acknowledged").GetBoolean())
                throw new IOException("Candidate not ready.");
            manifest.Start(candidate);
            await PopulateAsync(old == null ? [candidate] : [old, candidate], ct);
            if (await queue.InspectAsync(ct) != (0u, 0u)) throw new IOException("Queue not drained.");
            await verifier.VerifyAsync(candidate, manifest, ct);
            await store.AdvanceAsync(candidate, clock.GetUtcNow(), ct);
            if (await queue.DeadLettersAsync(ct) != deadLetters) throw new IOException("Quarantine count changed.");
            ct.ThrowIfCancellationRequested();
            owner.SwapPending = true;
            await SwapAsync(old, candidate, ct);
            owner.SwapPending = false;
            log.LogInformation("Activated {Index} with {Count} projected rows", candidate, manifest.Rows.Count);
            return 0;
        }
        catch (Exception ex)
        {
            log.LogError("Search rebuild stopped after {ErrorKind}. Check alias and writer ownership.", ex.GetType().Name);
            return 1;
        }
    }

    private async Task PopulateAsync(string[] targets, CancellationToken ct)
    {
        using var intake = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = subscription.RunAsync(targets, () => ready.TrySetResult(), intake.Token);
        try
        {
            await Task.WhenAny(ready.Task, running).WaitAsync(ct);
            if (running.IsCompleted) throw new IOException("Subscription inactive.");
            await foreach (var page in inventory.ReadPagesAsync(ct))
            {
                if (running.IsCompleted) throw new IOException("Subscription interrupted.");
                await BulkAsync(targets[^1], page, ct);
            }
            while (true)
            {
                var (remaining, consumers) = await queue.InspectAsync(ct);
                if (running.IsCompleted || consumers != 1) throw new IOException("Subscription lost.");
                if (remaining == 0) break;
                await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
            }
        }
        finally
        {
            await intake.CancelAsync();
            await running;
        }
    }

    private async Task BulkAsync(string candidate, FlightSnapshotV1[] page, CancellationToken ct)
    {
        var lines = new StringBuilder();
        foreach (var row in page)
        {
            var doc = writer.Prepare(row);
            manifest.Record(candidate, doc);
            lines.Append(JsonSerializer.Serialize(new { create = new { _id = row.Id.ToString(CultureInfo.InvariantCulture) } }))
                .Append('\n').Append(JsonSerializer.Serialize(doc, ElasticsearchClient.Json)).Append('\n');
        }
        using var content = new StringContent(lines.ToString(), Encoding.UTF8, "application/x-ndjson");
        var response = await client.SendAsync(HttpMethod.Post, $"{candidate}/_bulk?refresh=wait_for", content, ct);
        var items = response.RequireSuccess().GetProperty("items");
        if (items.GetArrayLength() != page.Length) throw new IOException("Incomplete bulk result.");
        for (int i = 0; i < page.Length; i++)
        {
            var item = items[i].GetProperty("create");
            if (item.GetProperty("_id").GetString() != page[i].Id.ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException("Unexpected bulk item.");
            int status = item.GetProperty("status").GetInt32();
            if (status == 409)
            {
                var result = await writer.ApplyAsync(candidate, page[i], ct);
                if (result.Result == InboxResult.Conflict) throw new InvalidDataException("Inconsistent export.");
            }
            else if (status != 201 || item.GetProperty("_shards").GetProperty("failed").GetInt32() != 0)
                throw new IOException("Bulk item failed.");
        }
    }

    private async Task<string?> ResolveAliasAsync(CancellationToken ct)
    {
        var response = await client.SendAsync(HttpMethod.Get, $"_alias/{Alias}", null, ct);
        if (response.Status == HttpStatusCode.NotFound && response.Body.GetProperty("status").GetInt32() == 404) return null;
        string name = response.RequireSuccess().EnumerateObject().Single().Name;
        if (!name.StartsWith(Alias + "-", StringComparison.Ordinal) ||
            name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            throw new InvalidDataException("Unexpected flight alias.");
        return name;
    }

    private async Task SwapAsync(string? old, string candidate, CancellationToken ct)
    {
        var actions = new List<object>();
        if (old != null) actions.Add(new { remove = new { index = old, alias = Alias, must_exist = true } });
        actions.Add(new { add = new { index = candidate, alias = Alias } });
        try
        {
            var result = (await client.SendAsync(HttpMethod.Post, "_aliases", new { actions }, ct)).RequireSuccess();
            if (result.GetProperty("acknowledged").GetBoolean() &&
                (!result.TryGetProperty("errors", out var errors) || !errors.GetBoolean())) return;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or JsonException)
        {
            log.LogWarning("Checking alias after uncertain swap response");
        }
        if (await ResolveAliasAsync(CancellationToken.None) != candidate)
            throw new IOException("Alias change unconfirmed.");
    }
}
