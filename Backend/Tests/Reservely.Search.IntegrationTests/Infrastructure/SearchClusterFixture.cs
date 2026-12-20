using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Contracts;
using Reservely.Messaging;
using Reservely.Messaging.RabbitMq;
using Reservely.Search.Api;
using Reservely.Search.Api.Domain;
using Reservely.Search.Api.Features.IndexFlight;
using Reservely.Search.Api.Features.RebuildIndex;
using Reservely.Search.Api.Features.SearchFlights;
using Reservely.Search.Api.Infrastructure;
using StackExchange.Redis;
using Xunit;

namespace Reservely.Search.IntegrationTests.Infrastructure;

internal sealed class SearchFactAttribute : FactAttribute
{
    public SearchFactAttribute([CallerFilePath] string? sourceFilePath = null,
        [CallerLineNumber] int sourceLineNumber = 0) : base(sourceFilePath, sourceLineNumber)
    {
        if (Environment.GetEnvironmentVariable("SEARCH_CI") != "1")
            Skip = "Requires disposable Search CI services";
    }
}

// One disposable job, serial tests, one new physical index and Redis namespace per build.
// The two test assemblies run consecutively and share only the previous alias and empty queue.
internal sealed class SearchClusterFixture : IAsyncDisposable
{
    private const string Origin = "http://127.0.0.1:9200";
    private readonly string user;
    private readonly WebApplicationFactory<SearchOptions> api;
    private WebApplicationFactory<SearchOptions>? projector;
    private readonly HttpClient management = new(new HttpClientHandler { AllowAutoRedirect = false })
        { BaseAddress = new Uri(Origin) };
    private readonly ConnectionMultiplexer redis;
    private readonly string source;
    private string? created;
    public CancellationToken Token => TestContext.Current.CancellationToken;
    public HttpClient Api { get; }
    public QueueProbe Probe { get; }
    public IDatabase Redis => redis.GetDatabase();

    private static string Required(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
        ? value : throw new InvalidOperationException($"Missing disposable CI setting {name}");

    public SearchClusterFixture()
    {
        var run = Required("GITHUB_RUN_ID");
        var attempt = Required("GITHUB_RUN_ATTEMPT");
        if (Required("SEARCH_CI") != "1" || Required("GITHUB_ACTIONS") != "true" ||
            !run.All(char.IsAsciiDigit) || !attempt.All(char.IsAsciiDigit) ||
            Required("MESSAGING_TEST_VHOST") != $"/reservely-ci-{run}-{attempt}" ||
            Required("SEARCH_ELASTIC_ORIGIN") != Origin)
            throw new InvalidOperationException("Expected an isolated GitHub Actions Search job.");
        user = $"search_{run}_{attempt}";
        source = Broker("search_reader", "SEARCH_AMQP_PASSWORD");
        Probe = new(new(source, true), new(Broker("search_quarantine", "SEARCH_QUARANTINE_PASSWORD"), true),
            RabbitConsumer.InspectAsync);
        management.DefaultRequestHeaders.Authorization = new("ApiKey", Required("SEARCH_REBUILD_KEY"));
        redis = ConnectionMultiplexer.Connect("127.0.0.1:6379,allowAdmin=true,password=" + Required("REDIS_ADMIN_PASSWORD"));
        api = Host("api", "SEARCH_API_KEY");
        Api = api.CreateClient();
    }

    private static string Broker(string user, string password) =>
        $"amqp://{user}:{Uri.EscapeDataString(Required(password))}@127.0.0.1:5672/{Uri.EscapeDataString(Required("MESSAGING_TEST_VHOST"))}";

    private WebApplicationFactory<SearchOptions> Host(string role, string credential, Action<IServiceCollection>? configure = null) =>
        new WebApplicationFactory<SearchOptions>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Testing").UseSetting("Search:Role", role)
                .UseSetting("Search:ElasticOrigin", Origin)
                .UseSetting("Search:ElasticApiKey", Required(credential))
                .UseSetting("Search:Redis", $"127.0.0.1:6379,user={user},password={Required("SEARCH_REDIS_PASSWORD")}");
            if (role == "projector") host.UseSetting("Messaging:Uri", source);
            if (configure != null)
            {
                host.UseSetting("Search:PreflightVerified", "true");
                host.ConfigureTestServices(configure);
            }
        });

    public Task BuildAsync(params FlightDocumentV1[] rows) => BuildDuringAsync(() => Task.CompletedTask, rows);

    public async Task BuildDuringAsync(Func<Task> during, params FlightDocumentV1[] rows)
    {
        using var export = new HttpClient(new ExportHandler(async () =>
        {
            await during();
            return new HttpResponseMessage(HttpStatusCode.OK)
                { Content = JsonContent.Create(new { items = rows, nextCursor = (string?)null }) };
        })) { BaseAddress = new Uri("http://inventory.test") };
        await BuildFromInventoryAsync(export);
    }

    public async Task InterruptAsync()
    {
        bool requested = false;
        using var export = new HttpClient(new ExportHandler(() =>
        {
            requested = true;
            throw new IOException("Export interrupted");
        })) { BaseAddress = new Uri("http://inventory.test") };
        Assert.Equal(1, await RunAsync(export));
        Assert.True(requested);
    }

    private sealed class ExportHandler(Func<Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send();
    }

    public async Task BuildFromInventoryAsync(HttpClient export)
    {
        var before = created;
        Assert.Equal(0, await RunAsync(export));
        created = await IndexAsync();
        Assert.NotEqual(before, created);
        Assert.Matches("^reservely-flights-[0-9a-f]{32}$", created);
        Assert.Equal(0u, await Probe.DeadLettersAsync(Token));
    }

    private async Task<int> RunAsync(HttpClient export)
    {
        // The one-shot entry point exits the host. Run the command in-process with the
        // same projection services and an injectable export transport for race barriers.
        await using var host = Host("projector", "SEARCH_REBUILD_KEY", services =>
        {
            services.Remove(services.Single(d => d.ImplementationType == typeof(ProjectionWorker)));
            services.AddSingleton(new SearchOptions(SearchRole.Rebuild));
            services.AddSingleton(new InventoryExportClient(export));
            services.AddSingleton<IQueueProbe>(Probe);
            services.AddSingleton<RebuildManifest>();
            services.AddSingleton<IndexVerifier>();
            services.AddSingleton<RebuildCommand>();
        });
        return await host.Services.GetRequiredService<RebuildCommand>().RunAsync(Token);
    }

    public async Task StartProjectorAsync()
    {
        projector = Host("projector", "SEARCH_PROJECTOR_KEY");
        _ = projector.Services;
        await UntilAsync(async () => await Probe.InspectAsync(Token) == (0u, 1u));
    }

    public async Task PublishAsync(params FlightSnapshotV1[] snapshots)
    {
        await using var publisher = new RabbitPublisher(new BrokerOptions(Broker("inventory_publisher", "INVENTORY_AMQP_PASSWORD"), true));
        foreach (var row in snapshots)
        {
            const string type = nameof(FlightUpdatedV1);
            var id = Guid.NewGuid();
            var bytes = EventCodec.Encode(new EventEnvelope<object>(id, type, 1, "flight", row.Id, row.Revision,
                DateTime.UtcNow, "test", Guid.NewGuid(), null, row));
            Assert.Equal(PublishOutcome.Confirmed, await publisher.PublishAsync(
                new(id, Guid.NewGuid(), EventRoutes.For(type, 1), bytes, 1), Token));
        }
    }

    public async Task<string> IndexAsync() =>
        (await api.Services.GetRequiredService<IFlightIndex>().ResolveAsync(Token)).Index;

    public async Task<long?> RevisionAsync(int id) =>
        (await new ProjectionStore(new ElasticsearchClient(management)).ReadAsync<FlightSearchDocument>(
            await IndexAsync(), id.ToString(CultureInfo.InvariantCulture), Token, visible: true))?.Source.Revision;

    public async Task<FlightPage> PageAsync(string url) => (await Api.GetFromJsonAsync<FlightPage>(url, Token))!;

    public Task WarmAsync(string url) => UntilAsync(async () => !(await PageAsync(url)).CacheDegraded);

    public async Task<(string Today, string Next)> RouteVersionsAsync(string from, string to, DateTime date)
    {
        var prefix = $"search:v1:{created}:{from}:{to}:";
        async Task<string> Version(DateTime day) =>
            (string?)await Redis.StringGetAsync(prefix + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture))
                ?? throw new InvalidOperationException("Missing cache version");
        return (await Version(date), await Version(date.AddDays(1)));
    }

    public async Task SetCacheAccessAsync(bool enabled)
    {
        Assert.NotNull(created);
        var grant = enabled ? "+" : "-";
        await Redis.ExecuteAsync("ACL", "SETUSER", user, grant + "get", grant + "set",
            grant + "setex", grant + "psetex");
    }

    public async Task SetReadBlockAsync(string index, bool blocked)
    {
        Assert.Equal(created, index);
        using var response = await management.PutAsJsonAsync($"{index}/_settings", new { index = new
            { blocks = new { read = blocked } } }, Token);
        response.EnsureSuccessStatusCode();
    }

    public async Task UntilAsync(Func<Task<bool>> ready)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        while (!await ready()) await Task.Delay(200, deadline.Token);
    }

    public async Task StopProjectorAsync()
    {
        if (projector != null) await projector.DisposeAsync();
        projector = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopProjectorAsync();
        await api.DisposeAsync();
        management.Dispose();
        await redis.DisposeAsync();
    }
}
