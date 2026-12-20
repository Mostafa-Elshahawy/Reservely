using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Search.Api.Domain;
using Reservely.Search.Api.Infrastructure;
using Xunit;

namespace Reservely.Search.IntegrationTests;

public class SearchApiTests
{
    private static WebApplicationFactory<Program> CreateFactory(SearchFixture f) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
            StartupTests.Configure(host).ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(f);
                services.AddSingleton<IFlightIndex>(f);
                services.AddSingleton<IRedisStrings>(f);
            }));

    [Fact]
    public async Task TwoConsecutiveCutoffCrossingsFailClosed()
    {
        var f = new SearchFixture();
        f.Departure = f.Now.AddHours(4).AddSeconds(1);
        f.AfterSearch = () =>
        {
            f.Now = f.Now.AddSeconds(1);
            f.Departure = f.Departure?.AddSeconds(1);
        };
        await using var factory = CreateFactory(f);
        using var client = factory.CreateClient();
        string url = $"/api/search/flights?from={Place.From("Egypt","Cairo").Id}&to={Place.From("UK","London").Id}&date=2026-12-20&passengers=1";
        using var result = await client.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, result.StatusCode);
        Assert.Equal(2, f.Searches);
    }

    [Fact]
    public async Task ValidateBeforeStorageAndFailClosedEvenOnWarmPages()
    {
        var f = new SearchFixture();
        await using var factory = CreateFactory(f);
        using var client = factory.CreateClient();
        var ct = TestContext.Current.CancellationToken;
        foreach (string path in new[] { "cities?q=c", "flights?from=x" })
        {
            var invalid = await client.GetAsync("/api/search/" + path, ct);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.True(invalid.Headers.CacheControl?.NoStore);
        }
        Assert.Equal(0, f.Reads);
        var body = await client.GetStringAsync("/api/search/cities?q=ca&lang=ar", ct);
        using var cities = JsonDocument.Parse(body);
        Assert.Equal("القاهرة", cities.RootElement.GetProperty("items")[0].GetProperty("city").GetString());
        string url = $"/api/search/flights?from={Place.From("Egypt","Cairo").Id}&to={Place.From("UK","London").Id}&date=2026-12-20&passengers=1";
        await client.GetStringAsync(url + "&minPrice=1", ct);
        await client.GetStringAsync(url + "&minPrice=1.00&page=1", ct);
        Assert.Equal(1, f.Searches);
        f.Unavailable = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync(url + "&minPrice=1", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", ct)).StatusCode);
    }
}
