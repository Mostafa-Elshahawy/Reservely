using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Reservely.Auth.Infrastructure.Persistence;
using Xunit;

namespace Reservely.Auth.IntegrationTests;

public sealed class StartupTests
{
    [Fact]
    public async Task PartialSeedRestartsCleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        await using var db = new AuthDbContext(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync(ct);
        db.Roles.Add(new IdentityRole("User") { NormalizedName = "USER" });
        await db.SaveChangesAsync(ct);

        for (var start = 0; start < 2; start++)
        {
            await using var factory = new AuthFactory(connection);
            using var client = factory.CreateClient();
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready", ct)).StatusCode);
            Assert.Equal(2, await db.Roles.CountAsync(ct));
            Assert.True(await db.Roles.AnyAsync(role => role.NormalizedName == "ADMIN", ct));
        }
    }

    [Fact]
    public async Task DatabaseOutageAffectsOnlyReadiness()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        await using var factory = new AuthFactory(connection);
        using var client = factory.CreateClient();
        await connection.CloseAsync();
        connection.ConnectionString = $"Data Source={Guid.NewGuid()}.db;Mode=ReadOnly";

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready", ct)).StatusCode);
    }
}
