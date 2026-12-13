using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Reservely.Auth.Infrastructure.Persistence;

namespace Reservely.Auth.IntegrationTests;

internal sealed class AuthFactory(SqliteConnection? connection, TestKeys? keys = null, string activeKid = "old",
    string? database = null, Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor? barrier = null) : WebApplicationFactory<Api.Program>
{
    private readonly TestKeys ring = keys ?? new TestKeys();

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && keys is null) ring.Dispose();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Auth", database ?? "Data Source=unused");
        builder.UseSetting("Cors:AllowedOrigins:0", "https://client.test");
        builder.UseSetting("Jwt:Issuer", "https://gateway.test");
        builder.UseSetting("Jwt:Audience", "reservely-test");
        builder.UseSetting("Jwt:ActiveKid", activeKid);
        builder.UseSetting("Jwt:PrivateKeyPath", ring.PathFor(activeKid + ".pem"));
        builder.UseSetting("Jwt:PublicKeys:0:Kid", "old");
        builder.UseSetting("Jwt:PublicKeys:0:Path", ring.PathFor("old.pub"));
        builder.UseSetting("Jwt:PublicKeys:1:Kid", "new");
        builder.UseSetting("Jwt:PublicKeys:1:Path", ring.PathFor("new.pub"));
        if (barrier != null)
        {
            builder.ConfigureServices(services =>
                services.ConfigureDbContext<AuthDbContext>(options => options.AddInterceptors(barrier)));
            return;
        }
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IDbContextOptionsConfiguration<AuthDbContext>>();
            services.AddDbContext<AuthDbContext>(options =>
            {
                if (connection != null) options.UseSqlite(connection);
                else options.UseSqlite(database);
            });
        });
    }
}

internal sealed class TestKeys : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();

    public TestKeys()
    {
        Generate("old");
        Generate("new");
    }

    public string PathFor(string name) => Path.Combine(directory.FullName, name);

    public void Generate(string kid, int size = 2048)
    {
        using var rsa = System.Security.Cryptography.RSA.Create(size);
        File.WriteAllText(PathFor(kid + ".pem"), rsa.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(PathFor(kid + ".pub"), rsa.ExportSubjectPublicKeyInfoPem());
    }

    public void Dispose() => directory.Delete(true);
}
