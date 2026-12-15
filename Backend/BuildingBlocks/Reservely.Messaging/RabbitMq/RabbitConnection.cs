using System.Net.Security;
using RabbitMQ.Client;

namespace Reservely.Messaging.RabbitMq;

internal static class RabbitConnection
{
    internal static ConnectionFactory Factory(BrokerOptions options) => new()
    {
        Uri = options.Uri,
        Ssl = new SslOption
        {
            Enabled = options.Uri.Scheme == "amqps",
            ServerName = options.Uri.Host,
            AcceptablePolicyErrors = SslPolicyErrors.None
        },
        AutomaticRecoveryEnabled = false,
        RequestedConnectionTimeout = TimeSpan.FromSeconds(5)
    };

    internal static async Task<IPublishSession> OpenAsync(BrokerOptions options, CancellationToken ct)
    {
        var connection = await Factory(options).CreateConnectionAsync(ct);
        try
        {
            // The client correlates mandatory returns by sequence number, before the corresponding ack.
            var confirms = new CreateChannelOptions(publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true);
            var channel = await connection.CreateChannelAsync(confirms, ct);
            return new PublishSession(connection, channel);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private sealed class PublishSession(IConnection connection, IChannel channel) : IPublishSession
    {
        public Task SendAsync(Claim claim, CancellationToken ct) =>
            channel.BasicPublishAsync(TopologyManifest.Events, claim.Route, mandatory: true,
                RabbitPublisher.Properties(claim), claim.Payload, ct).AsTask();

        public async ValueTask DisposeAsync()
        {
            try { await channel.DisposeAsync(); }
            finally { await connection.DisposeAsync(); }
        }
    }
}
