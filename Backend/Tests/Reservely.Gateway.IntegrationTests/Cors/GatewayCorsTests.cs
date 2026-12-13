using System.Net;
using Reservely.Gateway.IntegrationTests.Infrastructure;

namespace Reservely.Gateway.IntegrationTests.Cors;

public sealed class GatewayCorsTests
{
    private const string FrontendOrigin = "http://localhost:3000";

    [Fact]
    public async Task AddsFrontendCorsHeadersToPayloadTooLargeResponse()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(cancellationToken);
        await using var factory = new ReservelyGatewayFactory(upstream.BaseAddress);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = new ByteArrayContent(new byte[1_048_577])
        };
        request.Headers.Add("Origin", FrontendOrigin);

        using var response = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        AssertFrontendOrigin(response);
        Assert.Equal(0, upstream.RequestCount);
    }

    [Fact]
    public async Task AddsFrontendCorsHeadersAndExposesRetryAfterOnRateLimit()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(cancellationToken);
        await using var factory = new ReservelyGatewayFactory(
            upstream.BaseAddress,
            publicSearchPermitLimit: 1,
            publicSearchWindowSeconds: 60);
        using var client = factory.CreateClient();

        using var accepted = await client.GetAsync(
            "/api/flight/searchAvailability",
            cancellationToken);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "/api/flight/searchAvailability");
        request.Headers.Add("Origin", FrontendOrigin);

        using var rejected = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        AssertFrontendOrigin(rejected);
        Assert.True(rejected.Headers.TryGetValues(
            "Access-Control-Expose-Headers",
            out var exposedHeaders));
        Assert.Contains(
            exposedHeaders.SelectMany(value => value.Split(',')),
            value => value.Trim().Equals("Retry-After", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ReplacesUpstreamCorsHeaderWithSingleGatewayPolicyHeader()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(cancellationToken);
        upstream.AddWildcardCorsHeader = true;
        await using var factory = new ReservelyGatewayFactory(upstream.BaseAddress);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/flight/all");
        request.Headers.Add("Origin", FrontendOrigin);

        using var response = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertFrontendOrigin(response);
        Assert.Equal("true", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Credentials")));
        var exposedHeaders = response.Headers
            .GetValues("Access-Control-Expose-Headers")
            .Single();
        Assert.DoesNotContain("X-Upstream", exposedHeaders, StringComparison.Ordinal);
        Assert.Contains("Retry-After", exposedHeaders, StringComparison.Ordinal);
    }

    private static void AssertFrontendOrigin(HttpResponseMessage response)
    {
        var values = response.Headers.GetValues("Access-Control-Allow-Origin");
        Assert.Equal(FrontendOrigin, Assert.Single(values));
    }
}
