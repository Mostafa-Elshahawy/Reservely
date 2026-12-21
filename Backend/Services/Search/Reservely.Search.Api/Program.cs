using Reservely.Observability;
using Reservely.Messaging;
using Reservely.Messaging.RabbitMq;
using Reservely.Search.Api;
using Reservely.Search.Api.Features.IndexFlight;
using Reservely.Search.Api.Features.RebuildIndex;
using Reservely.Search.Api.Infrastructure;
using Reservely.Search.Api.Features.SearchFlights;

if (args is ["--probe-ready"])
{
    Environment.ExitCode = await ReadinessProbe.RunAsync();
    return;
}
var builder = WebApplication.CreateBuilder(args);
// Hosting request diagnostics include the raw passenger query string.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
var role = SearchOptions.ParseRole(builder.Configuration["Search:Role"]);
builder.AddReservelyTelemetry($"reservely.search.{role.ToString().ToLowerInvariant()}");
var allowInsecure = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing");
var elastic = SearchOptions.Origin(builder.Configuration["Search:ElasticOrigin"], allowInsecure);
var apiKey = SearchOptions.Secret(builder.Configuration["Search:ElasticApiKey"]);
SearchOptions.ValidateRedis(builder.Configuration["Search:Redis"], allowInsecure);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new SearchOptions(role));
builder.Services.AddHttpClient<ElasticsearchClient>(http =>
{
    http.BaseAddress = elastic;
    http.DefaultRequestHeaders.Authorization = new("ApiKey", apiKey);
    http.Timeout = TimeSpan.FromSeconds(10);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
builder.Services.AddSingleton<IFlightIndex, ElasticsearchFlightIndex>();
builder.Services.AddSingleton<IRedisStrings, RedisStrings>();
builder.Services.AddSingleton<RedisSearchCache>();
if (role == SearchRole.Api) builder.Services.AddSingleton<SearchReader>();
if (role is SearchRole.Projector or SearchRole.Rebuild)
{
    // Allow the consumer to drain and release Elasticsearch ownership before process exit.
    builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(45));
    var source = new BrokerOptions(builder.Configuration["Messaging:Uri"], allowInsecure);
    builder.Services.AddSingleton(source);
    builder.Services.AddSingleton<ProjectionStore>();
    builder.Services.AddSingleton<ProjectionOwnership>();
    builder.Services.AddSingleton<IProjectionInvalidator>(sp => sp.GetRequiredService<RedisSearchCache>());
    builder.Services.AddHostedService<RedisRecovery>();
    builder.Services.AddSingleton<ProjectionWriter>();
    builder.Services.AddSingleton(new ProjectionTargets());
    builder.Services.AddSingleton<FlightInbox>();
    builder.Services.AddSingleton<IInboxTransaction>(sp => sp.GetRequiredService<FlightInbox>());
    builder.Services.AddSingleton<InboxConsumer>();
    builder.Services.AddSingleton<RabbitConsumer>();
    builder.Services.AddSingleton<IProjectionSubscription, ProjectionSubscription>();
    if (role == SearchRole.Projector) builder.Services.AddHostedService<ProjectionWorker>();
    else
    {
        builder.Services.AddSingleton<RebuildManifest>();
        var verifier = new BrokerOptions(builder.Configuration["Search:QuarantineUri"], allowInsecure);
        builder.Services.AddSingleton<IQueueProbe>(new QueueProbe(source, verifier, RabbitConsumer.InspectAsync));
        builder.Services.AddSingleton<IndexVerifier>();
        builder.Services.AddSingleton<RebuildCommand>();
        var origin = SearchOptions.Origin(builder.Configuration["Inventory:BaseAddress"], allowInsecure);
        var key = SearchOptions.Secret(builder.Configuration["Inventory:ExportKey"]);
        builder.Services.AddHttpClient<InventoryExportClient>(http =>
        {
            http.BaseAddress = origin;
            http.DefaultRequestHeaders.Add("X-Inventory-Key", key);
            http.Timeout = TimeSpan.FromSeconds(10);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
          .RemoveAllLoggers();
    }
}
await using var app = builder.Build();
if (role == SearchRole.Rebuild)
{
    await app.StartAsync();
    try
    {
        Environment.ExitCode = await app.Services.GetRequiredService<RebuildCommand>()
            .RunAsync(app.Lifetime.ApplicationStopping);
    }
    finally { await app.StopAsync(); }
    return;
}
if (role == SearchRole.Api) app.MapSearch();
await app.RunAsync();

public partial class Program;
