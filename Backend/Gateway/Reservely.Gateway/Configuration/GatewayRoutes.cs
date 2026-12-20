using Yarp.ReverseProxy.Configuration;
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
        IReadOnlyList<ClusterConfig> Clusters) Create(Uri reservationBaseAddress, Uri authBaseAddress, Uri inventoryBaseAddress, Uri searchBaseAddress)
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
            Cluster(Search, searchBaseAddress)]);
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

    private static ClusterConfig Cluster(string id, Uri address)
    {
        if (!address.IsAbsoluteUri || address.Scheme is not ("http" or "https"))
            throw new ArgumentException("Expected an absolute HTTP or HTTPS address.", nameof(address));
        return new ClusterConfig
        {
            ClusterId = id,
            Destinations = new Dictionary<string, DestinationConfig>
            {
                ["primary"] = new() { Address = new Uri(address, "/").ToString() }
            }
        };
    }
}
