using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Reservation.IntegrationTests.Infrastructure;
using Polly.CircuitBreaker;

namespace Reservely.Reservation.IntegrationTests;

[Collection(nameof(ReservationFactory))]
public sealed class InventoryCircuitTests(ReservationFactory factory) : IClassFixture<ReservationFactory>
{
    private sealed class Inventory : HttpMessageHandler
    {
        public int Calls;
        public HttpStatusCode Status = HttpStatusCode.ServiceUnavailable;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(Status));
        }
    }

    [Fact]
    public async Task OutageOpensCircuitWithoutRepeatingPostsAndAllowsRecovery()
    {
        var ct = TestContext.Current.CancellationToken;
        var inventory = new Inventory();
        await using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddHttpClient("inventory").ConfigurePrimaryHttpMessageHandler(() => inventory)));
        using var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("inventory");
        for (var i = 0; i < 5; i++)
        {
            using var result = await client.PostAsync("internal/inventory/holds", null, ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, result.StatusCode);
        }
        Assert.Equal(5, inventory.Calls);
        await Assert.ThrowsAnyAsync<BrokenCircuitException>(() => client.GetAsync("internal/inventory/holds/ready", ct));
        Assert.Equal(5, inventory.Calls);
        inventory.Status = HttpStatusCode.Conflict;
        await Task.Delay(TimeSpan.FromMilliseconds(5200), ct);
        for (var i = 0; i < 6; i++)
        {
            using var result = await client.PostAsync("internal/inventory/holds", null, ct);
            Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
        }
        Assert.Equal(11, inventory.Calls);
    }
}
