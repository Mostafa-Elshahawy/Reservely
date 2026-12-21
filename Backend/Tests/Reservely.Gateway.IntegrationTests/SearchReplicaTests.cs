using Microsoft.AspNetCore.Hosting;
using Reservely.Gateway.IntegrationTests.Infrastructure;

namespace Reservely.Gateway.IntegrationTests;

public sealed class SearchReplicaTests
{
    [Fact]
    public async Task SearchBalancesAndRemovesAnUnreadyReplica()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await StubUpstream.StartAsync(ct);
        await using var first = await StubUpstream.StartAsync(ct);
        await using var second = await StubUpstream.StartAsync(ct);
        first.GetLocationPath = "/first";
        second.GetLocationPath = "/second";
        await using var gateway = new ReservelyGatewayFactory(api.BaseAddress, search: first.BaseAddress)
            .WithWebHostBuilder(b => b.UseSetting("Gateway:SearchReplicas:0", second.BaseAddress.ToString()));
        using var client = gateway.CreateClient();
        async Task<string[]> Pair()
        {
            var locations = new List<string>();
            for (var i = 0; i < 2; i++)
            {
                using var response = await client.GetAsync("/api/search/cities", ct);
                response.EnsureSuccessStatusCode();
                locations.Add(response.Headers.Location!.OriginalString);
            }
            return locations.Order().ToArray();
        }
        async Task Expect(string[] expected)
        {
            for (var i = 0; i < 30; i++)
            {
                if ((await Pair()).SequenceEqual(expected)) return;
                await Task.Delay(250, ct);
            }
            Assert.Equal(expected, await Pair());
        }
        Assert.Equal(["/first", "/second"], await Pair());
        second.IsReady = false;
        await Expect(["/first", "/first"]);
        second.IsReady = true;
        await Expect(["/first", "/second"]);
    }

    [Theory]
    [InlineData("ftp://search.test")]
    [InlineData("https://user:secret@search.test")]
    [InlineData("https://search.test/api")]
    public async Task RejectsInvalidReplicaOrigins(string value)
    {
        await using var factory = new ReservelyGatewayFactory(new Uri("http://localhost:5010"))
            .WithWebHostBuilder(b => b.UseSetting("Gateway:SearchReplicas:0", value));
        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }
}
