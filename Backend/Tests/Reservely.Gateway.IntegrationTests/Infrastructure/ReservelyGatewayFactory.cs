using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Reservely.Gateway.IntegrationTests.Infrastructure;

public sealed class ReservelyGatewayFactory(
    Uri reservationBaseAddress,
    int? publicSearchPermitLimit = null,
    int? publicSearchWindowSeconds = null,
    Uri? auth = null, Uri? inventory = null, Uri? search = null)
    : WebApplicationFactory<Reservely.Gateway.Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Gateway:SearchBaseAddress", (search ?? reservationBaseAddress).ToString());
        builder.UseSetting("Gateway:InventoryBaseAddress", (inventory ?? reservationBaseAddress).ToString());
        builder.UseSetting("Jwt:AuthBaseAddress", (auth ?? reservationBaseAddress).ToString());
        builder.UseSetting("Jwt:Issuer", "https://issuer.test");
        builder.UseSetting("Jwt:Audience", "test");
        builder.UseSetting("Gateway:ReservationBaseAddress", reservationBaseAddress.ToString());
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
