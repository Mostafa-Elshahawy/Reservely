using Yarp.ReverseProxy.Configuration;
using Reservely.Gateway.RateLimiting;

namespace Reservely.Gateway.Configuration;

public static class GatewayRoutes
{
    private const string LegacyApiCluster = "legacy-api";

    private static readonly string[] RoutePrefixes =
    [
        "/api/auth/{**catch-all}",
        "/api/flight/{**catch-all}",
        "/api/reservation/{**catch-all}",
        "/api/user/{**catch-all}",
        "/api/users/{**catch-all}"
    ];

    public static (
        IReadOnlyList<RouteConfig> Routes,
        IReadOnlyList<ClusterConfig> Clusters) Create(Uri upstreamBaseAddress)
    {
        ArgumentNullException.ThrowIfNull(upstreamBaseAddress);

        if (!upstreamBaseAddress.IsAbsoluteUri ||
            (upstreamBaseAddress.Scheme != Uri.UriSchemeHttp &&
             upstreamBaseAddress.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException(
                "The upstream base address must be an absolute HTTP or HTTPS URI.",
                nameof(upstreamBaseAddress));
        }

        var routes = new[]
        {
            new RouteConfig
            {
                RouteId = "public-flight-search",
                ClusterId = LegacyApiCluster,
                Order = -1,
                RateLimiterPolicy = GatewayRateLimitPolicies.PublicSearch,
                Match = new RouteMatch
                {
                    Path = "/api/flight/searchAvailability",
                    Methods = [HttpMethods.Get]
                }
            }
        }.Concat(RoutePrefixes
            .Select((path, index) => new RouteConfig
            {
                RouteId = $"legacy-api-{index + 1}",
                ClusterId = LegacyApiCluster,
                Match = new RouteMatch { Path = path }
            }))
            .ToArray();

        var clusters = new[]
        {
            new ClusterConfig
            {
                ClusterId = LegacyApiCluster,
                Destinations = new Dictionary<string, DestinationConfig>
                {
                    ["primary"] = new()
                    {
                        Address = new Uri(upstreamBaseAddress, "/").ToString()
                    }
                }
            }
        };

        return (routes, clusters);
    }
}
