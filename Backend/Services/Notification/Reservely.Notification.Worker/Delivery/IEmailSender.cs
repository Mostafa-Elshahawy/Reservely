using Reservely.Notification.Worker.Domain;

namespace Reservely.Notification.Worker.Delivery;

public enum NoticeKind { Confirmation, Cancellation }
public sealed record EmailMessage(Guid DeliveryKey, NoticeKind Kind);

public interface IEmailSender
{
    Task<SendResult> SendAsync(EmailMessage message, CancellationToken ct);
}
