using Reservely.Messaging;
using Reservely.Messaging.RabbitMq;
using Reservely.Search.Api;
using Reservely.Search.Api.Features.IndexFlight;
using Reservely.Search.Api.Features.RebuildIndex;
using Reservely.Search.Api.Infrastructure;
using Reservely.Search.Api.Features.SearchFlights;

var builder = WebApplication.CreateBuilder(args);
// Hosting request diagnostics include the raw passenger query string.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
var role = SearchOptions.ParseRole(builder.Configuration["Search:Role"]);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new SearchOptions(role));
builder.Services.AddHttpClient<ElasticsearchClient>(http =>
{
    http.BaseAddress = new Uri(builder.Configuration["Search:ElasticOrigin"]!, UriKind.Absolute);
    http.DefaultRequestHeaders.Authorization = new("ApiKey", builder.Configuration["Search:ElasticApiKey"]);
    http.Timeout = TimeSpan.FromSeconds(10);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<IFlightIndex, ElasticsearchFlightIndex>();
builder.Services.AddSingleton<IRedisStrings, RedisStrings>();
builder.Services.AddSingleton<RedisSearchCache>();
if (role == SearchRole.Api) builder.Services.AddSingleton<SearchReader>();
if (role is SearchRole.Projector or SearchRole.Rebuild)
{
    var allowInsecure = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing");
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
        builder.Services.AddHttpClient<InventoryExportClient>(http =>
        {
            var key = builder.Configuration["Inventory:ExportKey"];
            if (!Uri.TryCreate(builder.Configuration["Inventory:BaseAddress"], UriKind.Absolute, out var origin) ||
                origin.Scheme is not ("http" or "https") || origin.UserInfo.Length != 0 ||
                origin.PathAndQuery != "/" || origin.Fragment.Length != 0 || string.IsNullOrWhiteSpace(key))
                throw new InvalidOperationException("Configure the private Inventory origin and export key.");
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
