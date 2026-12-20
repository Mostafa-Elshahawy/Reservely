using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Reservely.Messaging.RabbitMq;

namespace Reservely.Notification.Worker;

public sealed class NotificationOptions
{
    public bool Enabled { get; private init; }
    public DateTime ActivationUtc { get; private init; }
    public BrokerOptions? Broker { get; private init; }
    public string? ConnectionString { get; private init; }

    private NotificationOptions() { }

    public static NotificationOptions Load(IConfiguration configuration, IHostEnvironment environment)
    {
        if (!string.Equals(configuration["Notification:Sender"] ?? "Logging", "Logging", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only the Logging notification sender is supported.");

        if (!bool.TryParse(configuration["Notification:Enabled"] ?? "false", out var enabled))
            throw new InvalidOperationException("Notification:Enabled must be true or false.");
        if (!enabled) return new();

        var activation = configuration["Notification:ActivationUtc"];
        if (activation is null || activation.EndsWith(".Z", StringComparison.Ordinal) ||
            !DateTime.TryParseExact(activation, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var cutoff))
            throw new InvalidOperationException("Notification:ActivationUtc must be an ISO UTC timestamp ending in Z.");

        return new()
        {
            Enabled = true,
            ActivationUtc = cutoff,
            Broker = new BrokerOptions(configuration["Messaging:Uri"], environment.IsDevelopment()),
            ConnectionString = LoadSql(configuration, environment)
        };
    }

    internal static string LoadSql(IConfiguration configuration, IHostEnvironment environment)
    {
        try
        {
            var sql = new SqlConnectionStringBuilder(configuration.GetConnectionString("ReservelyDB"));
            if (!string.IsNullOrWhiteSpace(sql.DataSource) && !string.IsNullOrWhiteSpace(sql.InitialCatalog)
                && (sql.IntegratedSecurity || (!string.IsNullOrWhiteSpace(sql.UserID) && !string.IsNullOrWhiteSpace(sql.Password)))
                && (environment.IsDevelopment() || (sql.Encrypt != SqlConnectionEncryptOption.Optional && !sql.TrustServerCertificate)))
                return sql.ConnectionString;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            // SqlClient parse errors can include configuration values.
        }
        throw new InvalidOperationException("Configure ReservelyDB with credentials, encryption and certificate validation.");
    }
}
