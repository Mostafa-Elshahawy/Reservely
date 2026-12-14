namespace Reservely.Gateway.Configuration;

public sealed class GatewayOptions
{
    public const string SectionName = "Gateway";

    public required Uri ReservationBaseAddress { get; init; }

    public long MaxRequestBodyBytes { get; init; } = 1_048_576;

    public int PublicSearchPermitLimit { get; init; } = 60;

    public int PublicSearchWindowSeconds { get; init; } = 60;

    public string[] AllowedOrigins { get; init; } = ["http://localhost:3000"];
}
