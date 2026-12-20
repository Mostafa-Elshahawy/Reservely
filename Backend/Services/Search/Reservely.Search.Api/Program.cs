using Reservely.Messaging;
using Reservely.Messaging.RabbitMq;
using Reservely.Search.Api;
using Reservely.Search.Api.Features.IndexFlight;
using Reservely.Search.Api.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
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
if (role is SearchRole.Projector or SearchRole.Rebuild)
{
    builder.Services.AddSingleton(new BrokerOptions(builder.Configuration["Messaging:Uri"],
        builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing")));
    builder.Services.AddSingleton<ProjectionStore>();
    builder.Services.AddSingleton<IProjectionInvalidator, NoCacheInvalidator>();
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
app.Run();

public partial class Program;
