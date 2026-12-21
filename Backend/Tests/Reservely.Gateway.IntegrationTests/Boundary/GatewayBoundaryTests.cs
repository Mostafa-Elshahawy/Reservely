using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Reservely.Gateway.IntegrationTests.Infrastructure;

namespace Reservely.Gateway.IntegrationTests.Boundary;

public sealed class GatewayBoundaryTests
{
    private const string CorrelationHeader = "X-Correlation-ID";
    private const int MaximumRequestBodyBytes = 1_048_576;

    [Fact]
    public async Task BookingForwardsTraceAndCorrelationWithoutClientBaggage()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(ct);
        await using var factory = new ReservelyGatewayFactory(upstream.BaseAddress);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User");
        var trace = ActivityTraceId.CreateRandom();
        var parent = ActivitySpanId.CreateRandom();
        client.DefaultRequestHeaders.Add("traceparent", $"00-{trace}-{parent}-01");
        client.DefaultRequestHeaders.Add("baggage", "passenger=private");
        client.DefaultRequestHeaders.Add("Correlation-Context", "email=private");
        client.DefaultRequestHeaders.Add(CorrelationHeader, "booking-42");

        var request = await client.GetFromJsonAsync<UpstreamRequest>("/api/reservations", ct);
        Assert.NotNull(request);
        Assert.Equal("booking-42", request.CorrelationId);
        Assert.True(ActivityContext.TryParse(upstream.TraceParent, null, out var forwarded));
        Assert.Equal(trace, forwarded.TraceId);
        Assert.NotEqual(parent, forwarded.SpanId);
        Assert.Equal("", upstream.Baggage);
        Assert.Equal("", upstream.CorrelationContext);
    }

    public static TheoryData<string[]> InvalidCorrelationIds => new()
    {
        new[] { "first", "second" },
        new[] { "   " },
        new[] { new string('a', 129) },
        new[] { "invalid\rvalue" }
    };

    [Theory]
    [InlineData(null)]
    [InlineData("client-request_123")]
    public async Task PreservesOrCreatesCorrelationId(string? suppliedCorrelationId)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(cancellationToken);
        await using var factory = new ReservelyGatewayFactory(upstream.BaseAddress);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/search/cities");
        if (suppliedCorrelationId is not null)
        {
            request.Headers.Add(CorrelationHeader, suppliedCorrelationId);
        }

        using var response = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var responseCorrelationId = Assert.Single(response.Headers.GetValues(CorrelationHeader));
        var upstreamRequest = await response.Content.ReadFromJsonAsync<UpstreamRequest>(cancellationToken);
        Assert.NotNull(upstreamRequest);
        Assert.Equal(responseCorrelationId, upstreamRequest.CorrelationId);
        if (suppliedCorrelationId is null)
        {
            Assert.Matches("^[0-9a-f]{32}$", responseCorrelationId);
        }
        else
        {
            Assert.Equal(suppliedCorrelationId, responseCorrelationId);
        }
    }

    [Theory]
    [MemberData(nameof(InvalidCorrelationIds))]
    public async Task ReplacesInvalidCorrelationId(string[] invalidValues)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(cancellationToken);
        await using var factory = new ReservelyGatewayFactory(upstream.BaseAddress);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/search/cities");
        Assert.True(request.Headers.TryAddWithoutValidation(CorrelationHeader, invalidValues));

        using var response = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var responseCorrelationId = Assert.Single(response.Headers.GetValues(CorrelationHeader));
        Assert.Matches("^[0-9a-f]{32}$", responseCorrelationId);
        var upstreamRequest = await response.Content.ReadFromJsonAsync<UpstreamRequest>(cancellationToken);
        Assert.NotNull(upstreamRequest);
        Assert.Equal(responseCorrelationId, upstreamRequest.CorrelationId);
    }

    [Fact]
    public async Task RejectsDeclaredOversizedRequestWithProblemDetails()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(cancellationToken);
        await using var factory = new ReservelyGatewayFactory(upstream.BaseAddress);
        using var client = factory.CreateClient();
        using var content = new ByteArrayContent(new byte[MaximumRequestBodyBytes + 1]);

        using var response = await client.PostAsync("/api/auth/login", content, cancellationToken);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetailsContract>(cancellationToken);
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, problem?.Status);
        Assert.Equal(0, upstream.RequestCount);
    }

    [Fact]
    public async Task ConfiguresKestrelRequestBodyLimit()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(cancellationToken);
        await using var factory = new ReservelyGatewayFactory(upstream.BaseAddress);
        using var _ = factory.CreateClient();

        var options = factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;

        Assert.Equal(MaximumRequestBodyBytes, options.Limits.MaxRequestBodySize);
    }

    [Fact]
    public async Task PreservesPayloadTooLargeWhenProblemDetailsNegotiationDeclinesJson()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var upstream = await StubUpstream.StartAsync(cancellationToken);
        await using var factory = new ReservelyGatewayFactory(upstream.BaseAddress);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = new ByteArrayContent(new byte[MaximumRequestBodyBytes + 1])
        };
        request.Headers.Accept.ParseAdd("text/plain");

        using var response = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(0, upstream.RequestCount);
    }

    private sealed record ProblemDetailsContract(int? Status);
}
