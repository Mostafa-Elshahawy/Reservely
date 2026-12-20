using Reservely.Messaging;
using Reservely.Messaging.RabbitMq;
using Reservely.Search.Api;
using Reservely.Search.Api.Features.IndexFlight;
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
    builder.Services.AddSingleton(new BrokerOptions(builder.Configuration["Messaging:Uri"],
        builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing")));
    builder.Services.AddSingleton<ProjectionStore>();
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
}
var app = builder.Build();
if (role == SearchRole.Api) app.MapSearch();
app.Run();

public partial class Program;
