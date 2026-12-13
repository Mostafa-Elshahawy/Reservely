using System.Data.Common;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Net.Http.Headers;
using Xunit;

namespace Reservely.Auth.IntegrationTests;

public sealed class RefreshTests : AuthHttpTest
{
    [Fact]
    public async Task SessionReplacesLegacyRootCookieAndRotatesOnlyTheScopedCookie()
    {
        var refresh = new Uri("https://gateway.test/api/auth/refresh");
        var jar = new CookieContainer();
        void Apply(HttpResponseMessage response)
        {
            response.EnsureSuccessStatusCode();
            foreach (var header in response.Headers.GetValues("Set-Cookie"))
                jar.SetCookies(refresh, header);
        }

        jar.SetCookies(refresh, "refreshToken=legacy; Path=/; Secure; HttpOnly");
        Apply(await Register());
        Assert.Empty(jar.GetCookieHeader(new Uri(refresh, "/api/flight")));
        var cookie = jar.GetCookieHeader(refresh);
        Assert.StartsWith("refreshToken=", cookie);
        Apply(await Session(cookie));
        Assert.NotEqual(cookie, jar.GetCookieHeader(refresh));
        Apply(await Session(jar.GetCookieHeader(refresh), "logout"));
        Assert.Empty(jar.GetCookieHeader(refresh));
    }

    [Fact]
    public async Task ReplayRevokesOnlyOneFamily()
    {
        var initial = await Register();
        var cookie = Cookie(initial);
        var secondDevice = Cookie(await Login());
        var rotated = await Session(cookie);
        var successor = Cookie(rotated);
        Assert.NotEqual(cookie, successor);
        var expiry = SetCookieHeaderValue.Parse(ScopedHeader(initial)).Expires!.Value;
        Assert.InRange(expiry, DateTimeOffset.UtcNow.AddDays(10).AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(10));
        Assert.Equal(expiry, SetCookieHeaderValue.Parse(ScopedHeader(rotated)).Expires);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Session(cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Session(successor)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Session(secondDevice)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await Client.GetAsync("/api/auth/refresh", Ct)).StatusCode);
    }

    [Fact]
    public async Task DigestOnlyAndExpiredSessionCleared()
    {
        var cookie = Cookie(await Register());
        var raw = cookie.Split('=')[1];
        Assert.Equal(32, Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlDecode(raw).Length);
        await InScope(async (db, _) =>
        {
            var digest = await db.Database.SqlQueryRaw<string>("SELECT Digest AS Value FROM SessionTokens").SingleAsync(Ct);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))), digest);
            await db.Database.ExecuteSqlRawAsync("UPDATE RefreshFamilies SET ExpiresAt = '2000-01-01'", Ct);
        });

        foreach (var value in new[] { cookie, "", "refreshToken=bogus" })
        {
            var result = await Session(value);
            Assert.Equal(HttpStatusCode.Unauthorized, result.StatusCode);
            Assert.True(result.Headers.CacheControl?.NoStore);
            Assert.StartsWith("refreshToken=;", ScopedHeader(result));
        }
    }

    [Theory]
    [InlineData("logout")]
    [InlineData("revoke")]
    public async Task LogoutTwice(string action)
    {
        var cookie = Cookie(await Register());
        var successor = Cookie(await Session(cookie));
        foreach (var value in new[] { cookie, cookie, "" })
        {
            var result = await Session(value, action);
            Assert.Equal(HttpStatusCode.NoContent, result.StatusCode);
            Assert.StartsWith("refreshToken=;", ScopedHeader(result));
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await Session(successor)).StatusCode);
    }

    [Fact]
    public async Task FailureRollsBackAccountAndRefreshConsumption()
    {
        async Task FailInserts() => await InScope(async (db, _) =>
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER fail BEFORE INSERT ON SessionTokens BEGIN SELECT RAISE(ABORT, 'test'); END;
                """, Ct));
        async Task RestoreInserts() => await InScope(async (db, _) =>
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail", Ct));
        await FailInserts();
        Assert.Equal(HttpStatusCode.InternalServerError, (await Register()).StatusCode);
        await RestoreInserts();
        var cookie = Cookie(await Register());
        await FailInserts();
        Assert.Equal(HttpStatusCode.InternalServerError, (await Session(cookie)).StatusCode);
        await RestoreInserts();
        Assert.Equal(HttpStatusCode.OK, (await Session(cookie)).StatusCode);
    }

    [Fact]
    public async Task ConcurrentRefresh() => await Race();
}

public sealed class SqlServerRefreshTests : AuthHttpTest
{
    public static bool Enabled => Environment.GetEnvironmentVariable("AUTH_TEST_SQL") != null;
    protected override string? SqlServer => Environment.GetEnvironmentVariable("AUTH_TEST_SQL");

    [Fact(Skip = "Disposable SQL Server runs in CI", SkipUnless = nameof(Enabled))]
    public async Task ConcurrentRefresh() => await Race();
}

// Hold both SQL requests at the first family write with independent transactions open.
internal sealed class RefreshBarrier : DbCommandInterceptor
{
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int arrivals;
    public bool BothArrived => ready.Task.IsCompletedSuccessfully;

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (command.CommandText.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) &&
            command.CommandText.Contains("[RefreshFamilies]", StringComparison.Ordinal))
        {
            Assert.NotNull(command.Transaction);
            if (Interlocked.Increment(ref arrivals) == 2) ready.TrySetResult();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
        }
        return result;
    }
}
