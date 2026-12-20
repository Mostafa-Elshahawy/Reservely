using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Reservely.Search.IntegrationTests;

public class StartupTests
{
    internal static IWebHostBuilder Configure(IWebHostBuilder host) => host
        .UseEnvironment("Production")
        .UseSetting("Search:ElasticOrigin", "https://elastic")
        .UseSetting("Search:ElasticApiKey", "test")
        .UseSetting("Search:Redis", "redis,password=test,ssl=true");

    [Theory]
    [InlineData("Search:ElasticApiKey", "")]
    [InlineData("Search:ElasticOrigin", "http://elastic")]
    [InlineData("Search:ElasticOrigin", "https://user@test")]
    [InlineData("Search:Redis", "redis,ssl=true")]
    [InlineData("Search:Redis", "redis,password=test")]
    public async Task InvalidCredentialsOrTransportPreventStartup(string setting, string value)
    {
        await using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
            Configure(host).UseSetting(setting, value));
        Assert.Throws<InvalidOperationException>(() => app.CreateClient());
    }

    [Theory]
    [InlineData("projector", "Messaging:Uri", "")]
    [InlineData("projector", "Messaging:Uri", "amqp://reader:test@broker/%2Freservely")]
    [InlineData("rebuild", "Search:QuarantineUri", "")]
    [InlineData("rebuild", "Inventory:ExportKey", "")]
    [InlineData("rebuild", "Inventory:BaseAddress", "http://inventory")]
    public async Task WorkersRequirePrivateCredentials(string role, string setting, string value)
    {
        await using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
            Configure(host).UseSetting("Search:Role", role)
                .UseSetting("Messaging:Uri", "amqps://reader:test@broker/%2Freservely")
                .UseSetting("Search:QuarantineUri", "amqps://probe:test@broker/%2Freservely")
                .UseSetting("Inventory:BaseAddress", "https://inventory")
                .UseSetting("Inventory:ExportKey", "test")
                .UseSetting(setting, value));
        if (setting == "Inventory:ExportKey" || setting == "Inventory:BaseAddress")
            Assert.Throws<InvalidOperationException>(() => app.CreateClient());
        else
            Assert.Throws<ArgumentException>(() => app.CreateClient());
    }

    [Fact]
    public async Task ApiStartsWithoutBrokerOrInventoryAndSuppressesRequestDetails()
    {
        await using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(host => Configure(host));
        var logger = app.Services.GetRequiredService<ILoggerFactory>()
            .CreateLogger("Microsoft.AspNetCore.Hosting.Diagnostics");
        Assert.False(logger.IsEnabled(LogLevel.Information));
    }
}
