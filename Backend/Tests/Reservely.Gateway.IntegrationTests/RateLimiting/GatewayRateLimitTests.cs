using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Reservely.Gateway.IntegrationTests.Infrastructure;

namespace Reservely.Gateway.IntegrationTests.RateLimiting;

public sealed class GatewayRateLimitTests
{
    [Fact]
    public async Task RateLimitsRepeatedPublicSearchRequests()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(cancellationToken);
        await using var factory = new ReservelyGatewayFactory(
            upstream.BaseAddress,
            publicSearchPermitLimit: 2,
            publicSearchWindowSeconds: 60);
        using var client = factory.CreateClient();

        using var first = await client.GetAsync(
            "/api/search/flights",
            cancellationToken);
        using var second = await client.GetAsync(
            "/api/search/flights",
            cancellationToken);
        using var rejected = await client.GetAsync(
            "/api/search/flights",
            cancellationToken);

        using var rejectedCity = await client.GetAsync("/api/search/cities", cancellationToken);
        Assert.Equal(HttpStatusCode.TooManyRequests, rejectedCity.StatusCode);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(rejected.Headers.RetryAfter);
        var problem = await rejected.Content.ReadFromJsonAsync<ProblemDetailsContract>(cancellationToken);
        Assert.Equal(StatusCodes.Status429TooManyRequests, problem?.Status);
        Assert.Equal(2, upstream.RequestCount);
    }

    [Fact]
    public async Task DoesNotApplySearchLimitToNeighboringFlightRoutes()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(cancellationToken);
        await using var factory = new ReservelyGatewayFactory(
            upstream.BaseAddress,
            publicSearchPermitLimit: 2,
            publicSearchWindowSeconds: 60);
        using var client = factory.CreateClient();

        for (var requestNumber = 0; requestNumber < 3; requestNumber++)
        {
            using var response = await client.GetAsync("/api/flight/all", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(3, upstream.RequestCount);
    }

    [Fact]
    public async Task PreservesTooManyRequestsWhenProblemDetailsNegotiationDeclinesJson()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(cancellationToken);
        await using var factory = new ReservelyGatewayFactory(
            upstream.BaseAddress,
            publicSearchPermitLimit: 1,
            publicSearchWindowSeconds: 60);
        using var client = factory.CreateClient();

        using var accepted = await client.GetAsync(
            "/api/search/flights",
            cancellationToken);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "/api/search/flights");
        request.Headers.Accept.ParseAdd("text/plain");

        using var rejected = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Equal("text/plain", rejected.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(rejected.Headers.RetryAfter);
        Assert.Equal(1, upstream.RequestCount);
    }

    private sealed record ProblemDetailsContract(int? Status);
}
