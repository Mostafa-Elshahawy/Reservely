using System.Net;
using System.Net.Http.Json;
using Reservely.Gateway.IntegrationTests.Infrastructure;

namespace Reservely.Gateway.IntegrationTests;

public sealed class AuthRoutingTests
{
    [Fact]
    public async Task OwnerRoutesUseReservationCluster()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await StubUpstream.StartAsync(ct);
        await using var auth = await StubUpstream.StartAsync(ct);
        await using var factory = new ReservelyGatewayFactory(api.BaseAddress, auth: auth.BaseAddress);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Correlation-ID", "test-42");
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User");
        client.DefaultRequestHeaders.Add("X-Inventory-Key", "untrusted");
        var user = await client.GetFromJsonAsync<UpstreamRequest>("/api/reservations", ct);
        Assert.Equal("test-42", user!.CorrelationId);
        Assert.Empty(user.InventoryKey);
        Assert.Equal(client.DefaultRequestHeaders.Authorization.ToString(), user.Authorization);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/users/users", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/admin/reservations", ct)).StatusCode);
        Assert.Equal(1, api.RequestCount);
        Assert.Equal(0, auth.RequestCount);

        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("Admin");
        var admin = await client.GetFromJsonAsync<UpstreamRequest>("/api/users/users", ct);
        Assert.Equal("test-42", admin!.CorrelationId);
        Assert.Equal(client.DefaultRequestHeaders.Authorization.ToString(), admin.Authorization);
        Assert.Equal(1, auth.RequestCount);

        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User", expired: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me", ct)).StatusCode);
        client.DefaultRequestHeaders.Add("Cookie", "refreshToken=example");
        client.DefaultRequestHeaders.Add("X-Reservely-Request", "1");
        using var response = await client.PostAsync("/api/auth/refresh", null, ct);
        var refresh = await response.Content.ReadFromJsonAsync<UpstreamRequest>(ct);
        Assert.Equal("refreshToken=example", refresh!.Cookie);
        Assert.Equal(2, auth.RequestCount);
        auth.CreatedLocationPath = "/api/auth/me";
        using var created = await client.PostAsync("/api/auth/register", null, ct);
        Assert.Equal("/api/auth/me", created.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task RejectsBeforeProxy()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await StubUpstream.StartAsync(ct);
        await using var auth = await StubUpstream.StartAsync(ct);
        await using var factory = new ReservelyGatewayFactory(api.BaseAddress, auth: auth.BaseAddress);
        using var client = factory.CreateClient();

        foreach (var path in new[] { "/api/auth/me", "/api/users/users", "/api/admin/reservations", "/api/reservations" })
        {
            using var response = await client.GetAsync(path, ct);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/flight/create", null, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/auth/undefined", ct)).StatusCode);
        Assert.Equal(0, api.RequestCount);
        Assert.Equal(0, auth.RequestCount);
    }

    [Theory]
    [InlineData("/api/auth/me", HttpStatusCode.Unauthorized)]
    [InlineData("/api/auth/login", HttpStatusCode.RequestEntityTooLarge)]
    public async Task SessionErrorsAreNeverCached(string path, HttpStatusCode expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await StubUpstream.StartAsync(ct);
        await using var factory = new ReservelyGatewayFactory(api.BaseAddress);
        using var client = factory.CreateClient();
        using var response = expected == HttpStatusCode.Unauthorized
            ? await client.GetAsync(path, ct)
            : await client.PostAsync(path, new ByteArrayContent(new byte[1_048_577]), ct);
        Assert.Equal(expected, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(0, api.RequestCount);
    }

    [Fact]
    public async Task InvalidBearersNeverReachAuth()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await StubUpstream.StartAsync(ct);
        await using var auth = await StubUpstream.StartAsync(ct);
        await using var factory = new ReservelyGatewayFactory(api.BaseAddress, auth: auth.BaseAddress);
        using var client = factory.CreateClient();
        var token = StubUpstream.Bearer("User").Parameter!;
        foreach (var bearer in new[] { "garbage", "a.b.c", "e30.e30.e30", token[..^8] + "ffffffff" })
        {
            client.DefaultRequestHeaders.Authorization = new("Bearer", bearer);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me", ct)).StatusCode);
        }
        Assert.Equal(0, auth.RequestCount);
    }

    [Fact]
    public async Task PreflightAndSharedSessionLimit()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await StubUpstream.StartAsync(ct);
        await using var auth = await StubUpstream.StartAsync(ct);
        await using var factory = new ReservelyGatewayFactory(api.BaseAddress, auth: auth.BaseAddress);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Origin", "http://localhost:3000");
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/auth/refresh");
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "x-reservely-request");
        using var preflight = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.NoContent, preflight.StatusCode);
        Assert.Equal("true", Assert.Single(preflight.Headers.GetValues("Access-Control-Allow-Credentials")));
        Assert.Equal(0, auth.RequestCount);
        client.DefaultRequestHeaders.Add("X-Reservely-Request", "1");
        string[] actions = ["register", "login", "refresh", "revoke", "logout"];
        for (int i = 0; i < 10; ++i)
        {
            using var response = await client.PostAsync("/api/auth/" + actions[i % actions.Length], null, ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        using var limited = await client.PostAsync("/api/auth/login", null, ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
        Assert.True(limited.Headers.CacheControl?.NoStore);
        Assert.Equal(10, auth.RequestCount);
        Assert.Equal(0, api.RequestCount);
    }

    [Fact]
    public async Task OnlyCanonicalReservationRoutesArePublic()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await StubUpstream.StartAsync(ct);
        await using var factory = new ReservelyGatewayFactory(api.BaseAddress);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User", dual: true);
        foreach (var path in new[] { "/api/reservation/all", "/api/reservation/1", "/api/user/a/userreservation/all",
            "/api/user/a/userreservation/1", "/internal/inventory/holds/ready", "/api/reservations/no" })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/user/a/userreservation/create", null, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PatchAsync("/api/user/a/userreservation/cancel/1", null, ct)).StatusCode);
        Assert.False((await client.DeleteAsync("/api/reservations/1", ct)).IsSuccessStatusCode);
        Assert.Equal(0, api.RequestCount);
        foreach (var path in new[] { "/api/reservations", "/api/reservations/1", "/api/admin/reservations", "/api/admin/reservations/1" })
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/reservations", null, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PatchAsync("/api/reservations/1/cancel", null, ct)).StatusCode);
    }
}
