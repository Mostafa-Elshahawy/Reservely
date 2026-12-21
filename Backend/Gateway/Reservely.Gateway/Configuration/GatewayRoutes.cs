using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Health;
using Yarp.ReverseProxy.Forwarder;
using Reservely.Gateway.RateLimiting;

namespace Reservely.Gateway.Configuration;

public static class GatewayRoutes
{
    public const string Inventory = "inventory";
    public const string Search = "search";
    public const string Auth = "auth";
    private const string Reservation = "reservation";

    public static (
        IReadOnlyList<RouteConfig> Routes,
        IReadOnlyList<ClusterConfig> Clusters) Create(Uri reservationBaseAddress, Uri authBaseAddress, Uri inventoryBaseAddress, params Uri[] searchOrigins)
    {
        const string user = "/api/reservations";
        List<RouteConfig> routes =
        [
            Route(Auth, "GET", "/.well-known/openid-configuration"),
            Route(Auth, "GET", "/.well-known/jwks.json"),
            Route(Auth, "GET", "/api/auth/me", "default"),
            Route(Auth, "GET", "/api/users/users", "Admin"),
            Route(Auth, "POST", "/api/users/assignRole", "Admin"),
            Route(Auth, "DELETE", "/api/users/unassignRole", "Admin"),
            Route(Inventory, "GET", "/api/flight/all"),
            Route(Inventory, "GET", "/api/flight/get/{id}"),
            Route(Search, "GET", "/api/search/cities", limiter: GatewayRateLimitPolicies.PublicSearch),
            Route(Search, "GET", "/api/search/flights", limiter: GatewayRateLimitPolicies.PublicSearch),
            Route(Inventory, "POST", "/api/flight/create", "Admin"),
            Route(Inventory, "PATCH", "/api/flight/update/{id}", "Admin"),
            Route(Inventory, "DELETE", "/api/flight/delete/{id}", "Admin"),
            Route(Reservation, "GET", "/api/admin/reservations", "Admin"),
            Route(Reservation, "GET", "/api/admin/reservations/{id:int}", "Admin"),
            Route(Reservation, "GET", user, "User"),
            Route(Reservation, "GET", user + "/{id:int}", "User"),
            Route(Reservation, "POST", user, "User"),
            Route(Reservation, "PATCH", user + "/{id:int}/cancel", "User")
        ];
        foreach (var action in new[] { "register", "login", "refresh", "logout", "revoke" })
            routes.Add(Route(Auth, "POST", "/api/auth/" + action, limiter: GatewayRateLimitPolicies.Session));

        return (routes, [Cluster(Reservation, reservationBaseAddress), Cluster(Auth, authBaseAddress), Cluster(Inventory, inventoryBaseAddress),
            Cluster(Search, searchOrigins)]);
    }

    private static RouteConfig Route(string cluster, string method, string path,
        string policy = "anonymous", string? limiter = null) => new()
    {
        RouteId = method + " " + path,
        ClusterId = cluster,
        AuthorizationPolicy = policy,
        RateLimiterPolicy = limiter,
        Match = new RouteMatch { Path = path, Methods = [method] }
    };

    private static ClusterConfig Cluster(string id, params Uri[] addresses)
    {
        var destinations = new Dictionary<string, DestinationConfig>();
        for (var i = 0; i < addresses.Length; i++)
        {
            var address = addresses[i];
            if (!address.IsAbsoluteUri || address.Scheme is not ("http" or "https"))
                throw new ArgumentException("Expected an absolute HTTP or HTTPS address.", nameof(addresses));
            destinations[i == 0 ? "primary" : $"replica-{i}"] = new() { Address = address.AbsoluteUri };
        }
        return new ClusterConfig
        {
            ClusterId = id,
            Destinations = destinations,
            HttpRequest = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromSeconds(30) },
            LoadBalancingPolicy = "RoundRobin",
            HealthCheck = destinations.Count > 1 ? new HealthCheckConfig
            {
                AvailableDestinationsPolicy = HealthCheckConstants.AvailableDestinations.HealthyAndUnknown,
                Active = new ActiveHealthCheckConfig
                {
                    Enabled = true, Policy = "ConsecutiveFailures", Path = "/health/ready",
                    Interval = TimeSpan.FromSeconds(2), Timeout = TimeSpan.FromSeconds(1)
                }
            } : null,
            Metadata = new Dictionary<string, string>
            {
                [ConsecutiveFailuresHealthPolicyOptions.ThresholdMetadataName] = "2"
            }
        };
    }
}
