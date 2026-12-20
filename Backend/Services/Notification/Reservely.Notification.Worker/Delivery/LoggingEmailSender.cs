using Microsoft.Extensions.Logging;
using Reservely.Notification.Worker.Domain;

namespace Reservely.Notification.Worker.Delivery;

public sealed class LoggingEmailSender(ILogger<LoggingEmailSender> logger) : IEmailSender
{
    public Task<SendResult> SendAsync(EmailMessage message, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        logger.LogInformation("Simulated email acceptance {DeliveryKey} {Kind}", message.DeliveryKey, message.Kind);
        return Task.FromResult(new SendResult(SendOutcome.Simulated, $"simulated:{message.DeliveryKey:N}"));
    }
}
