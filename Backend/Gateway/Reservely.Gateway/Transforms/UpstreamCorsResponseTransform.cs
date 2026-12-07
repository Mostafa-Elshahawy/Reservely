using Yarp.ReverseProxy.Transforms;

namespace Reservely.Gateway.Transforms;

public static class UpstreamCorsResponseTransform
{
    private static readonly string[] CorsResponseHeaders =
    [
        "Access-Control-Allow-Credentials",
        "Access-Control-Allow-Headers",
        "Access-Control-Allow-Methods",
        "Access-Control-Allow-Origin",
        "Access-Control-Expose-Headers",
        "Access-Control-Max-Age"
    ];

    public static ValueTask ApplyAsync(ResponseTransformContext context)
    {
        foreach (var header in CorsResponseHeaders)
        {
            context.ProxyResponse?.Headers.Remove(header);
            context.HttpContext.Response.Headers.Remove(header);
        }

        return ValueTask.CompletedTask;
    }
}
