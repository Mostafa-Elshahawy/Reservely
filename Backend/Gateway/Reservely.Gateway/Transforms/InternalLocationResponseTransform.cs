using Yarp.ReverseProxy.Transforms;

namespace Reservely.Gateway.Transforms;

public static class InternalLocationResponseTransform
{
    public static ValueTask ApplyAsync(
        ResponseTransformContext context,
        Uri upstreamBaseAddress)
    {
        var location = context.ProxyResponse?.Headers.Location;
        if (location is null ||
            !location.IsAbsoluteUri ||
            !HasSameAuthority(location, upstreamBaseAddress))
        {
            return ValueTask.CompletedTask;
        }

        var relativeLocation = location.PathAndQuery + location.Fragment;
        context.ProxyResponse!.Headers.Location = new Uri(relativeLocation, UriKind.Relative);
        context.HttpContext.Response.Headers.Location = relativeLocation;
        return ValueTask.CompletedTask;
    }

    private static bool HasSameAuthority(Uri candidate, Uri expected) =>
        candidate.Scheme.Equals(expected.Scheme, StringComparison.OrdinalIgnoreCase) &&
        candidate.Host.Equals(expected.Host, StringComparison.OrdinalIgnoreCase) &&
        candidate.Port == expected.Port;
}
