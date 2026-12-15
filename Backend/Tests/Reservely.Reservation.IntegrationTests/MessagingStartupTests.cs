using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Messaging;
using Xunit;
using Reservely.Reservation.IntegrationTests.Infrastructure;

namespace Reservely.Reservation.IntegrationTests;

[Collection(nameof(ReservationFactory))]
public sealed class MessagingStartupTests
{
    [Fact]
    public async Task DisabledByDefaultAndRejectsInvalidEnabledConfiguration()
    {
        await using var root = new ReservationFactory();
        await root.InitializeAsync();
        using var client = root.CreateClient();
        Assert.Null(root.Services.GetService<IEventTransport>());
        await using var invalid = root.WithWebHostBuilder(b => b.UseSetting("Messaging:DispatchEnabled", "true")
            .UseSetting("Messaging:Uri", "invalid"));
        Assert.Throws<ArgumentException>(() => invalid.CreateClient());
    }

    [Fact]
    public async Task OfflineBrokerDoesNotPreventStartup()
    {
        await using var root = new ReservationFactory();
        await root.InitializeAsync();
        await using var enabled = root.WithWebHostBuilder(b => b.UseEnvironment("Testing")
            .UseSetting("Messaging:DispatchEnabled", "true")
            .UseSetting("Messaging:Uri", "amqp://test:placeholder@127.0.0.1:1/%2Freservely"));
        using var client = enabled.CreateClient();
        Assert.NotNull(enabled.Services.GetService<IEventTransport>());
        using var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode);
    }
}
