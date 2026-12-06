using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Reservely.Gateway.IntegrationTests.Infrastructure;

public sealed class ReservelyGatewayFactory(Uri upstreamBaseAddress)
    : WebApplicationFactory<Reservely.Gateway.Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Gateway:UpstreamBaseAddress", upstreamBaseAddress.ToString());
    }
}
