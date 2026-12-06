using Reservely.Gateway.Configuration;

namespace Reservely.Gateway;

public class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        var gatewayOptions = builder.Configuration
            .GetRequiredSection(GatewayOptions.SectionName)
            .Get<GatewayOptions>()
            ?? throw new InvalidOperationException("Gateway configuration is required.");
        var (routes, clusters) = GatewayRoutes.Create(gatewayOptions.UpstreamBaseAddress);

        builder.Services
            .AddOptions<GatewayOptions>()
            .BindConfiguration(GatewayOptions.SectionName)
            .Validate(
                options => options.UpstreamBaseAddress.IsAbsoluteUri &&
                    (options.UpstreamBaseAddress.Scheme == Uri.UriSchemeHttp ||
                     options.UpstreamBaseAddress.Scheme == Uri.UriSchemeHttps),
                "Gateway:UpstreamBaseAddress must be an absolute HTTP or HTTPS URI.")
            .ValidateOnStart();
        builder.Services.AddReverseProxy().LoadFromMemory(routes, clusters);

        var app = builder.Build();

        app.MapReverseProxy();

        app.Run();
    }
}
