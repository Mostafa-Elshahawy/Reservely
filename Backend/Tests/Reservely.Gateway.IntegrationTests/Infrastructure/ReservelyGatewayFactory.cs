using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Reservely.Gateway.IntegrationTests.Infrastructure;

public sealed class ReservelyGatewayFactory(
    Uri upstreamBaseAddress,
    int? publicSearchPermitLimit = null,
    int? publicSearchWindowSeconds = null,
    Uri? auth = null, Uri? inventory = null)
    : WebApplicationFactory<Reservely.Gateway.Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Gateway:InventoryBaseAddress", (inventory ?? upstreamBaseAddress).ToString());
        builder.UseSetting("Jwt:AuthBaseAddress", (auth ?? upstreamBaseAddress).ToString());
        builder.UseSetting("Jwt:Issuer", "https://issuer.test");
        builder.UseSetting("Jwt:Audience", "test");
        builder.UseSetting("Gateway:UpstreamBaseAddress", upstreamBaseAddress.ToString());
        if (publicSearchPermitLimit is not null)
        {
            builder.UseSetting(
                "Gateway:PublicSearchPermitLimit",
                publicSearchPermitLimit.Value.ToString());
        }

        if (publicSearchWindowSeconds is not null)
        {
            builder.UseSetting(
                "Gateway:PublicSearchWindowSeconds",
                publicSearchWindowSeconds.Value.ToString());
        }
    }
}
