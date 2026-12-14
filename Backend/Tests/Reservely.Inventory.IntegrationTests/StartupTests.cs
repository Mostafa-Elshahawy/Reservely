using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Reservely.Inventory.Infrastructure.Persistence;
using Xunit;

namespace Reservely.Inventory.IntegrationTests;

internal sealed class InventoryFactory(bool duplicate = false) : WebApplicationFactory<Api.Program>
{
    internal readonly string ReservationKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    internal readonly string ExportKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Inventory", "Data Source=unused");
        builder.UseSetting("Internal:ReservationKey", ReservationKey);
        builder.UseSetting("Internal:ExportKey", duplicate ? ReservationKey : ExportKey);
        builder.UseSetting("Jwt:AuthBaseAddress", "http://127.0.0.1:1");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IDbContextOptionsConfiguration<InventoryDbContext>>();
            services.AddSingleton(_ =>
            {
                var connection = new SqliteConnection("Data Source=:memory:");
                connection.Open();
                return connection;
            });
            services.AddDbContext<InventoryDbContext>((sp, options) => options.UseSqlite(sp.GetRequiredService<SqliteConnection>()));
        });
    }
}

public sealed class StartupTests
{
    [Fact]
    public async Task StartsAndSeedsButRequiresKeysForReadiness()
    {
        await using var factory = new InventoryFactory();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready", TestContext.Current.CancellationToken)).StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        Assert.Equal(6, await db.Airports.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void RejectsSharedCredentials()
    {
        using var factory = new InventoryFactory(duplicate: true);
        Assert.Contains("Internal", Assert.Throws<InvalidOperationException>(() => factory.CreateClient()).Message);
    }
}
