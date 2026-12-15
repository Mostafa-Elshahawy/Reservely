namespace Reservely.Messaging.RabbitMq;

public sealed class BrokerOptions
{
    public Uri Uri { get; }

    public BrokerOptions(string? uri, bool allowInsecure = false)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var endpoint) ||
            !(endpoint.Scheme == "amqps" || allowInsecure && endpoint.Scheme == "amqp") ||
            endpoint.Host.Length == 0 || endpoint.Port == 0 ||
            endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 ||
            endpoint.UserInfo.Split(':') is not [{ Length: > 0 }, { Length: > 0 }] ||
            Uri.UnescapeDataString(endpoint.UserInfo.Split(':')[0]) == "guest" ||
            endpoint.Segments.Length != 2 || endpoint.Segments[1].EndsWith('/') ||
            !allowInsecure && Uri.UnescapeDataString(endpoint.Segments[1]) != TopologyManifest.Vhost)
            throw new ArgumentException("Configure a credentialed AMQPS endpoint and encoded private vhost.", nameof(uri));

        Uri = endpoint;
    }
}
