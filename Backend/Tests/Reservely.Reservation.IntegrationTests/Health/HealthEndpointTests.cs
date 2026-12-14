using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Reservely.Reservation.IntegrationTests.Infrastructure;
using Reservely.Gateway.IntegrationTests.Infrastructure;

namespace Reservely.Reservation.IntegrationTests.Health;

[Collection(nameof(ReservationFactory))]
public sealed class HealthEndpointTests(ReservationFactory factory)
    : IClassFixture<ReservationFactory>
{
    [Fact]
    public async Task ColdStartWithoutSigningKeysIsLiveButNotReady()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var auth = await StubUpstream.StartAsync(ct);
        auth.MetadataIssuer = "https://gateway.test";
        auth.MetadataUnavailable = true;
        await using var cold = new ReservationFactory { AuthAddress = auth.BaseAddress };
        await cold.InitializeAsync();
        using var client = cold.CreateClient();

        using var live = await client.GetAsync("/health/live", ct);
        using var ready = await client.GetAsync("/health/ready", ct);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
    }

    [Fact]
    public async Task WrongInventoryCredentialBlocksReadiness()
    {
        await using var broken = factory.WithWebHostBuilder(b => b.UseSetting("Inventory:ReservationKey",
            Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))));
        using var client = broken.CreateClient();
        var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task ProductionRejectsPlaintextSigningKeyOrigin()
    {
        await using var broken = factory.WithWebHostBuilder(b => b.UseEnvironment("Production")
            .UseSetting("Inventory:BaseAddress", "https://inventory.test"));
        Assert.Contains("HTTPS", Assert.Throws<InvalidOperationException>(() => broken.CreateClient()).Message);
    }

    [Fact]
    public async Task ProductionRejectsPlaintextInventoryAddress()
    {
        await using var broken = factory.WithWebHostBuilder(b => b.UseEnvironment("Production").UseSetting("ConnectionStrings:ReservelyDB", "Data Source=unused"));
        Assert.Contains("HTTPS", Assert.Throws<InvalidOperationException>(() => broken.CreateClient()).Message);
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task HealthEndpoint_ReturnsOk(string path)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            path,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ReadinessFollowsDatabaseAvailabilityWhileLivenessStaysHealthy()
    {
        using var client = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;

        try
        {
            factory.SetDatabaseReady(false);

            using var liveDuringOutage = await client.GetAsync("/health/live", cancellationToken);
            using var readyDuringOutage = await client.GetAsync("/health/ready", cancellationToken);

            Assert.Equal(HttpStatusCode.OK, liveDuringOutage.StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, readyDuringOutage.StatusCode);

            factory.SetDatabaseReady(true);
            using var readyAfterRecovery = await client.GetAsync("/health/ready", cancellationToken);

            Assert.Equal(HttpStatusCode.OK, readyAfterRecovery.StatusCode);
        }
        finally
        {
            factory.SetDatabaseReady(true);
        }
    }
}
