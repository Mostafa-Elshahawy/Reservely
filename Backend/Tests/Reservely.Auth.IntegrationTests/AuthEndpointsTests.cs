using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using Reservely.Auth.Api.Security;
using Reservely.Auth.Domain.Entities;
using Reservely.Auth.Infrastructure.Persistence;
using Xunit;

namespace Reservely.Auth.IntegrationTests;

public abstract class AuthHttpTest : IAsyncLifetime
{
    protected const string Email = "login@example.test";
    protected const string Password = "Password123!";
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();
    private readonly RefreshBarrier barrier = new();
    private AuthFactory factory = null!;
    protected HttpClient Client { get; private set; } = null!;
    protected virtual string? SqlServer => null;

    public ValueTask InitializeAsync()
    {
        factory = new AuthFactory(null, database: SqlServer ?? $"Data Source={directory.FullName}/test.db;Pooling=False",
            barrier: SqlServer != null ? barrier : null);
        Client = factory.CreateClient(new() { HandleCookies = false });
        Client.DefaultRequestHeaders.Add("X-Reservely-Request", "1");
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await factory.DisposeAsync();
        directory.Delete(true);
    }

    protected async Task InScope(Func<AuthDbContext, UserManager<User>, Task> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<AuthDbContext>(),
            scope.ServiceProvider.GetRequiredService<UserManager<User>>());
    }

    protected Task<HttpResponseMessage> Register(string email = Email, string password = Password) =>
        Client.PostAsJsonAsync("/api/auth/register", new { firstName = "Test", lastName = "User", email, password }, Ct);

    protected Task<HttpResponseMessage> Login(string email = Email, string password = Password) =>
        Client.PostAsJsonAsync("/api/auth/login", new { email, password }, Ct);

    protected Task<HttpResponseMessage> Session(string cookie, string action = "refresh")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/" + action);
        if (cookie.Length > 0) request.Headers.Add("Cookie", cookie);
        return Client.SendAsync(request, Ct);
    }

    protected static string ScopedHeader(HttpResponseMessage response)
    {
        var headers = response.Headers.GetValues("Set-Cookie").ToArray();
        var legacy = Assert.Single(headers, h => SetCookieHeaderValue.Parse(h).Path == "/");
        Assert.StartsWith("refreshToken=;", legacy);
        Assert.True(SetCookieHeaderValue.Parse(legacy).Expires < DateTimeOffset.UtcNow);
        return Assert.Single(headers, h => SetCookieHeaderValue.Parse(h).Path == "/api/auth");
    }

    protected static string Cookie(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return ScopedHeader(response).Split(';')[0];
    }

    protected async Task Authenticate(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Client.DefaultRequestHeaders.Authorization = new("Bearer", json.GetProperty("token").GetString());
    }

    protected async Task Race()
    {
        var cookie = Cookie(await Register());
        var results = await Task.WhenAll(Session(cookie), Session(cookie));
        if (SqlServer != null) Assert.True(barrier.BothArrived);
        var winner = Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Unauthorized);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Session(Cookie(winner))).StatusCode);
    }

    protected AccessTokenIssuer Issuer => factory.Services.GetRequiredService<AccessTokenIssuer>();
}

public sealed class AuthEndpointsTests : AuthHttpTest
{
    [Fact]
    public async Task RegisterAndLoginReturnTokenAndUser()
    {
        Client.DefaultRequestHeaders.Add("Origin", "https://client.test");
        foreach (var response in new[] { await Register(), await Login() })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var header = ScopedHeader(response);
            Assert.StartsWith("refreshToken=", header);
            Assert.DoesNotContain("domain=", header, StringComparison.OrdinalIgnoreCase);
            foreach (var flag in new[] { "secure", "httponly", "samesite=lax", "path=/api/auth", "expires=" })
                Assert.Contains(flag, header, StringComparison.OrdinalIgnoreCase);

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal(["token", "user"], body.EnumerateObject().Select(p => p.Name).Order());
            Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("token").GetString()));
            var user = body.GetProperty("user");
            Assert.Equal(["email", "firstName", "fullName", "id", "lastName", "roles"],
                user.EnumerateObject().Select(p => p.Name).Order());
            Assert.Equal(Email, user.GetProperty("email").GetString());
            Assert.Equal("Test User", user.GetProperty("fullName").GetString());
            Assert.Equal("User", Assert.Single(user.GetProperty("roles").EnumerateArray()).GetString());
        }
        Assert.Equal(HttpStatusCode.Conflict, (await Register(Email.ToUpperInvariant())).StatusCode);
    }

    [Fact]
    public async Task RejectsInvalidFields()
    {
        foreach (var password in new[] { "Short1!", "missingupper1!", "MISSINGLOWER1!", "MissingDigit!", "MissingSymbol1" })
            Assert.Equal(HttpStatusCode.BadRequest, (await Register(password: password)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Register("bad")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Login("bad")).StatusCode);
    }

    [Fact]
    public async Task InvalidLoginIsUniform()
    {
        Assert.Equal(HttpStatusCode.OK, (await Register()).StatusCode);
        var known = await Login(password: "wrong");
        var unknown = await Login("unknown@example.test");
        Assert.Equal(HttpStatusCode.Unauthorized, known.StatusCode);
        Assert.Equal(known.StatusCode, unknown.StatusCode);
        Assert.Equal("application/problem+json", known.Content.Headers.ContentType?.MediaType);
        Assert.Equal((await known.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("title").GetString(),
            (await unknown.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task FifthFailureLocksAccount()
    {
        Assert.Equal(HttpStatusCode.OK, (await Register()).StatusCode);
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login(password: "wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login()).StatusCode);
        await InScope(async (db, _) => Assert.InRange((await db.Users.SingleAsync(Ct)).LockoutEnd!.Value,
            DateTimeOffset.UtcNow.AddMinutes(14), DateTimeOffset.UtcNow.AddMinutes(16)));
    }

    [Fact]
    public async Task MissingRequestHeaderRejected()
    {
        Client.DefaultRequestHeaders.Clear();
        foreach (var action in new[] { "login", "register", "refresh", "logout", "revoke" })
            Assert.Equal(HttpStatusCode.Forbidden, (await Session("", action)).StatusCode);
        Client.DefaultRequestHeaders.Add("X-Reservely-Request", "1");
        Client.DefaultRequestHeaders.Add("Origin", "https://client.test.evil.test");
        Assert.Equal(HttpStatusCode.Forbidden, (await Register()).StatusCode);
    }

    [Fact]
    public async Task MeReflectsRoles()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.GetAsync("/api/auth/me", Ct)).StatusCode);
        await Authenticate(await Register());
        await InScope(async (db, manager) =>
            Assert.True((await manager.AddToRoleAsync(await db.Users.SingleAsync(Ct), "Admin")).Succeeded));
        var me = await Client.GetFromJsonAsync<JsonElement>("/api/auth/me", Ct);
        Assert.Contains("Admin", me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        await InScope(async (db, _) => await db.Users.ExecuteDeleteAsync(Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.GetAsync("/api/auth/me", Ct)).StatusCode);
    }

    [Fact]
    public void MissingClaimsPreventIssuance()
    {
        Assert.Throws<ArgumentException>(() => Issuer.Issue(new User { Email = " " }, ["User"]));
        Assert.Throws<ArgumentException>(() => Issuer.Issue(new User { Email = Email }, []));
    }
}
