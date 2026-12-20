using Reservely.Search.Api;

var builder = WebApplication.CreateBuilder(args);
var role = SearchOptions.ParseRole(builder.Configuration["Search:Role"]);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new SearchOptions(role));
var app = builder.Build();
app.Run();

public partial class Program;
