using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Messaging;
using Reservely.Messaging.RabbitMq;
using Microsoft.Extensions.Logging.Abstractions;
using Reservely.Contracts;
using Reservely.Search.Api.Domain;
using Reservely.Search.Api.Features.IndexFlight;
using Reservely.Search.Api.Features.RebuildIndex;
using Reservely.Search.Api.Infrastructure;
using Reservely.Search.IntegrationTests.Infrastructure;
using Xunit;

namespace Reservely.Search.IntegrationTests;

public class RebuildTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Passive_probes_use_separate_credentials_for_source_and_quarantine()
    {
        var source = new BrokerOptions("amqp://reader:test@broker/stage", true);
        var verifier = new BrokerOptions("amqp://observer:test@broker/stage", true);
        var calls = new List<(BrokerOptions, string)>();
        var probe = new QueueProbe(source, verifier, (credentials, queue, _) =>
        {
            calls.Add((credentials, queue));
            return Task.FromResult((2u, 0u));
        });
        await probe.InspectAsync(Ct);
        Assert.Equal(2u, await probe.DeadLettersAsync(Ct));
        Assert.Equal([(source, "search.flights.v1"), (verifier, "search.flights.v1.dead")], calls);
    }

    [Theory]
    [InlineData("amqp://reader:other@broker/stage")]
    [InlineData("amqp://%72eader:other@broker/stage")]
    [InlineData("amqp://observer:test@other/stage")]
    [InlineData("amqp://observer:test@broker/other")]
    [InlineData("amqp://observer:test@broker:5673/stage")]
    public void Quarantine_identity_must_be_distinct_on_same_broker_and_virtual_host(string endpoint)
    {
        var source = new BrokerOptions("amqp://reader:test@broker/stage", true);
        Assert.Throws<ArgumentException>(() => new QueueProbe(source, new BrokerOptions(endpoint, true),
            (_, _, _) => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData(1, null)]
    [InlineData(2, "a+b/")]
    public async Task Rejects_duplicate_id_or_cursor_and_escapes_cursor(int id, string? next)
    {
        static string Page(int id, string? nextCursor) => JsonSerializer.Serialize(new
            { items = new[] { new { id, revision = 1, isDeleted = true } }, nextCursor });
        using var handler = new RecordingHandler(Page(1, "a+b/"), Page(id, next));
        using var http = new HttpClient(handler) { BaseAddress = new("https://inventory") };
        var export = new InventoryExportClient(http);
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var page in export.ReadPagesAsync(Ct)) Assert.Single(page);
        });
        Assert.Equal("/internal/flights/export?includeDeleted=true&pageSize=100&cursor=a%2Bb%2F", handler.Requests.Last().Path);
    }

    [Theory]
    [InlineData("busy")]
    [InlineData("missing")]
    [InlineData("bootstrap-missing")]
    [InlineData("failed-item")]
    [InlineData("lag")]
    [InlineData("interrupted")]
    [InlineData("timeout-old")]
    [InlineData("timeout-unavailable")]
    [InlineData("dead-changed")]
    [InlineData("dead-unavailable")]
    [InlineData("timeout-new")]
    [InlineData("success")]
    [InlineData("concurrent")]
    [InlineData("lost-second")]
    public async Task Only_verified_candidate_can_replace_alias_after_drain(string scenario)
    {
        using var backend = new Backend(scenario);
        using var http = new HttpClient(backend) { BaseAddress = new("https://elastic") };
        using var inventory = new HttpClient(backend) { BaseAddress = new("https://inventory") };
        var client = new ElasticsearchClient(http);
        var store = new ProjectionStore(client);
        var manifest = new RebuildManifest();
        var writer = new ProjectionWriter(store, backend, TimeProvider.System, manifest);
        backend.Writer = writer;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Search:PreflightVerified"] = "true" }).Build();
        var command = new RebuildCommand(client, new ProjectionOwnership(client), backend, backend,
            new InventoryExportClient(inventory), writer, new IndexVerifier(client), manifest, store,
            config, TimeProvider.System, NullLogger<RebuildCommand>.Instance);
        var original = backend.Alias;
        var result = await command.RunAsync(Ct);
        if (scenario is "success" or "timeout-new" or "concurrent")
        {
            Assert.Equal(0, result);
            Assert.NotNull(backend.Candidate);
            Assert.Equal(backend.Candidate, backend.Alias);
            Assert.True(backend.ExportedWhileActive);
        }
        else
        {
            Assert.Equal(1, result);
            Assert.Equal(original, backend.Alias);
        }
        Assert.Equal(scenario.StartsWith("timeout") || scenario is "success" or "concurrent" ? 1 : 0, backend.Swaps);
        Assert.False(backend.ActiveAtSwap);
        Assert.Equal(scenario is not ("busy" or "timeout-old" or "timeout-unavailable"), backend.Released);
        if (scenario == "timeout-old")
        {
            backend.Alias = backend.Candidate; // delayed cluster-state publication
            Assert.False(backend.Released);
        }
        if (scenario == "concurrent")
        {
            Assert.Equal([DeliveryDecision.Ack, DeliveryDecision.Ack], backend.Decisions);
            Assert.True(backend.BulkConflict);
            foreach (var index in new[] { original!, backend.Alias! })
            {
                Assert.True(backend.Documents[(index, 8)].IsDeleted);
                Assert.Equal(3, backend.Documents[(index, 8)].Revision);
                Assert.Equal("A1", backend.Documents[(index, 21)].FlightNumber);
            }
        }
        if (scenario == "lost-second")
        {
            Assert.Equal([DeliveryDecision.LeaveUnacked], backend.Decisions);
            Assert.True(backend.Documents[(original!, 8)].IsDeleted);
            Assert.False(backend.Documents.ContainsKey((backend.Candidate!, 8)));
        }
    }

    [Fact]
    public void Stale_export_cannot_replace_concurrent_deletion_or_drop_new_flight_above_bound()
    {
        var manifest = new RebuildManifest();
        manifest.Start("candidate");
        manifest.Record("candidate", new(1, 3, true, "deleted", default));
        manifest.Record("candidate", new(20, 1, false, "new", default));
        manifest.Record("candidate", new(1, 2, false, "old", default));
        manifest.Record("live", new(1, 4, false, "other", default));
        Assert.Equal(2, manifest.Rows.Count);
        Assert.True(manifest.Rows[1].IsDeleted);
        Assert.Equal(3, manifest.Rows[1].Revision);
        Assert.Equal("new", manifest.Rows[20].SnapshotHash);
    }

    private sealed class Backend(string scenario) : HttpMessageHandler, IProjectionSubscription, IQueueProbe, IProjectionInvalidator
    {
        public string? Alias = scenario == "bootstrap-missing" ? null : "reservely-flights-old";
        public string? Candidate;
        public bool ActiveAtSwap, ExportedWhileActive, Released;
        public int Swaps;
        private bool active;
        private FlightSearchDocument? row;
        public ProjectionWriter Writer = null!;
        public Dictionary<(string Index, int Id), FlightSearchDocument> Documents = [];
        public List<DeliveryDecision> Decisions = [];
        public bool BulkConflict;
        private string[] targets = [];

        public Task InvalidateAsync(string generation, RouteDate? previous, RouteDate? current, CancellationToken ct)
            => Task.CompletedTask;

        public Task<(uint Ready, uint Consumers)> InspectAsync(CancellationToken ct) =>
            Task.FromResult((scenario == "lag" && Candidate != null && !active ? 1u : 0u, active ? 1u : 0u));

        public Task<uint> DeadLettersAsync(CancellationToken ct) =>
            scenario == "dead-unavailable" && Candidate != null ? throw new IOException() :
                Task.FromResult(scenario == "dead-changed" && Candidate != null ? 4u : 3u);

        public async Task RunAsync(string[] indices, Action ready, CancellationToken ct)
        {
            Assert.Equal(Alias == null ? [Candidate] : new[] { Alias, Candidate }, indices);
            targets = indices;
            active = true;
            ready();
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { }
            finally { active = false; }
        }

        private async Task DeliverAsync(FlightSnapshotV1 snapshot, CancellationToken ct)
        {
            const string type = nameof(FlightUpdatedV1);
            var payload = EventCodec.Encode(new EventEnvelope<object>(Guid.NewGuid(), type, 1, "flight", snapshot.Id,
                snapshot.Revision, DateTime.UtcNow, "test", Guid.NewGuid(), null, snapshot));
            var inbox = new FlightInbox(Writer, new ProjectionTargets(targets));
            await using var services = new ServiceCollection().AddSingleton<IInboxTransaction>(inbox).BuildServiceProvider();
            var consumer = new InboxConsumer(services.GetRequiredService<IServiceScopeFactory>());
            var delivery = new Delivery(FlightInbox.Queue, EventRoutes.For(type, 1), payload, EventCodec.Headers(payload));
            var decision = await consumer.HandleAsync(delivery, ct);
            Decisions.Add(decision);
            if (decision != DeliveryDecision.Ack) throw new IOException();
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            static HttpResponseMessage Reply(object body, HttpStatusCode status = HttpStatusCode.OK)
                => new(status) { Content = JsonContent.Create(body) };
            if (uri.Host == "inventory")
            {
                ExportedWhileActive = active && Alias != Candidate;
                if (scenario is "concurrent" or "lost-second")
                {
                    var date = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);
                    var stale = new FlightDocumentV1(8, 2, "Air", "A1", "Scheduled", "02:00", 1, 2, date,
                        date.AddHours(2), "CAI", "LHR", "Cairo", "Egypt", "London", "UK", date.AddDays(-1),
                        null, [new(0, 20, 10, 50m)]);
                    await DeliverAsync(new FlightTombstoneV1(8, 3), ct);
                    await DeliverAsync(stale with { Id = 21, Revision = 1 }, ct);
                    return Reply(new { items = new[] { stale }, nextCursor = (string?)null });
                }
                return Reply(new { items = new[] { new FlightTombstoneV1(8, 2) }, nextCursor = (string?)null });
            }
            if (uri.AbsolutePath.Contains("coordination"))
            {
                if (request.Method == HttpMethod.Delete)
                {
                    Released = !active && uri.Query.Contains("if_seq_no=7") && uri.Query.Contains("if_primary_term=2");
                    return Reply(new { result = "deleted" });
                }
                if (scenario == "busy") return new(HttpStatusCode.Conflict);
                return Reply(new { _seq_no = 7, _primary_term = 2, _shards = new { failed = 0 } });
            }
            if (uri.AbsolutePath.StartsWith("/_alias/") && scenario == "timeout-unavailable" && Swaps > 0)
                throw new HttpRequestException();
            if (uri.AbsolutePath.StartsWith("/_alias/"))
                return Alias == null ? Reply(new { status = 404 }, HttpStatusCode.NotFound)
                    : Reply(new Dictionary<string, object> { [Alias] = new { } });
            if (uri.AbsolutePath == "/_aliases")
            {
                Swaps++;
                ActiveAtSwap = active;
                var actions = (await request.Content!.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("actions");
                if (scenario is not ("timeout-old" or "timeout-unavailable"))
                    Alias = actions.EnumerateArray().Last().GetProperty("add").GetProperty("index").GetString();
                if (scenario.StartsWith("timeout")) throw new TaskCanceledException();
                return Reply(new { acknowledged = true });
            }
            if (uri.AbsolutePath.EndsWith("_bulk"))
            {
                if (scenario == "interrupted") throw new IOException();
                var lines = (await request.Content!.ReadAsStringAsync(ct)).Split('\n');
                row = JsonSerializer.Deserialize<FlightSearchDocument>(lines[1], ElasticsearchClient.Json);
                if (scenario == "concurrent")
                {
                    BulkConflict = JsonDocument.Parse(lines[0]).RootElement.GetProperty("create").GetProperty("_id").GetString() == "8";
                    return Reply(new { items = new[] { new { create = new { _id = "8", status = 409 } } } });
                }
                return Reply(new { items = new[] { new { create = new { _id = "8", status = scenario == "failed-item" ? 500 : 201,
                    _shards = new { failed = 0 } } } } });
            }
            if (uri.AbsolutePath.EndsWith("_search"))
            {
                object[] hits = scenario.EndsWith("missing") ? [] : [new { _id = "8", _source = row }];
                if (scenario == "concurrent")
                {
                    var query = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                    var id = query.GetProperty("query").TryGetProperty("bool", out var filter)
                        ? filter.GetProperty("filter")[0].GetProperty("term").GetProperty("id").GetInt32() : 0;
                    hits = Documents.Where(p => p.Key.Index == Candidate && (id == 0 || p.Key.Id == id))
                        .Select(p => new { _id = p.Key.Id.ToString(), _source = p.Value }).ToArray();
                }
                return Reply(new { timed_out = false, _shards = new { failed = 0 }, hits = new { hits } });
            }
            if (uri.AbsolutePath.EndsWith("_projection"))
                return request.Method == HttpMethod.Get ? Reply(new { found = false }, HttpStatusCode.NotFound)
                    : Reply(new { _shards = new { failed = 0 } });
            if (uri.AbsolutePath.Contains("/_doc/"))
            {
                var key = (uri.Segments[1].Trim('/'), int.Parse(uri.Segments.Last()));
                if (scenario == "lost-second" && key.Item1 == Candidate) return new(HttpStatusCode.ServiceUnavailable);
                if (request.Method == HttpMethod.Get)
                    return Documents.TryGetValue(key, out var value)
                        ? Reply(new { _source = value, _seq_no = 3, _primary_term = 1 })
                        : Reply(new { found = false }, HttpStatusCode.NotFound);
                Documents[key] = (await request.Content!.ReadFromJsonAsync<FlightSearchDocument>(ct))!;
                return Reply(new { _shards = new { failed = 0 } });
            }
            Candidate = uri.AbsolutePath.Trim('/');
            return Reply(new { acknowledged = true, shards_acknowledged = true });
        }
    }
}
