using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Reservely.API;
using Reservely.Infrastructure.ApplicationContext;

namespace Reservely.API.IntegrationTests.Infrastructure;

public sealed class ReservelyApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private HttpClient? _hostClient;

    public async ValueTask InitializeAsync()
    {
        await _connection.OpenAsync();
        _hostClient = CreateClient();

        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ReservelyDBContext>();
        await dbContext.Database.EnsureCreatedAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Secret"] = "integration-tests-only-signing-key-32-characters-minimum",
                ["Jwt:Issuer"] = "Reservely.IntegrationTests",
                ["Jwt:Audience"] = "Reservely.IntegrationTests"
            });
        });
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<ReservelyDBContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<ReservelyDBContext>>();
            services.AddDbContext<ReservelyDBContext>(options =>
                options.UseSqlite(_connection));
        });
    }

    public new async ValueTask DisposeAsync()
    {
        _hostClient?.Dispose();
        base.Dispose();
        await _connection.DisposeAsync();
    }
}
