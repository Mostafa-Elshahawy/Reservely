namespace Reservely.Gateway.Configuration;

public sealed class GatewayOptions
{
    public const string SectionName = "Gateway";

    public required Uri UpstreamBaseAddress { get; init; }
}
