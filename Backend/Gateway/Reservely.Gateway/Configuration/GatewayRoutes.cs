using Yarp.ReverseProxy.Configuration;
using Reservely.Gateway.RateLimiting;

namespace Reservely.Gateway.Configuration;

public static class GatewayRoutes
{
    public const string Auth = "auth";
    private const string Legacy = "legacy-api";

    public static (
        IReadOnlyList<RouteConfig> Routes,
        IReadOnlyList<ClusterConfig> Clusters) Create(Uri upstreamBaseAddress, Uri authBaseAddress)
    {
        const string user = "/api/user/{userId}/userreservation";
        List<RouteConfig> routes =
        [
            Route(Auth, "GET", "/.well-known/openid-configuration"),
            Route(Auth, "GET", "/.well-known/jwks.json"),
            Route(Auth, "GET", "/api/auth/me", "default"),
            Route(Auth, "GET", "/api/users/users", "Admin"),
            Route(Auth, "POST", "/api/users/assignRole", "Admin"),
            Route(Auth, "DELETE", "/api/users/unassignRole", "Admin"),
            Route(Legacy, "GET", "/api/flight/all"),
            Route(Legacy, "GET", "/api/flight/get/{id}"),
            Route(Legacy, "GET", "/api/flight/searchAvailability", limiter: GatewayRateLimitPolicies.PublicSearch),
            Route(Legacy, "POST", "/api/flight/create", "Admin"),
            Route(Legacy, "PATCH", "/api/flight/update/{id}", "Admin"),
            Route(Legacy, "DELETE", "/api/flight/delete/{id}", "Admin"),
            Route(Legacy, "GET", "/api/reservation/all", "Admin"),
            Route(Legacy, "GET", "/api/reservation/{id:int}", "Admin"),
            Route(Legacy, "GET", user + "/all", "User"),
            Route(Legacy, "GET", user + "/{id:int}", "User"),
            Route(Legacy, "POST", user + "/create", "User"),
            Route(Legacy, "PATCH", user + "/cancel/{id}", "User")
        ];
        foreach (var action in new[] { "register", "login", "refresh", "logout", "revoke" })
            routes.Add(Route(Auth, "POST", "/api/auth/" + action, limiter: GatewayRateLimitPolicies.Session));

        return (routes, [Cluster(Legacy, upstreamBaseAddress), Cluster(Auth, authBaseAddress)]);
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
