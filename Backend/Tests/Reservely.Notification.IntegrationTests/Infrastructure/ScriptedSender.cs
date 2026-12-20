using Reservely.Notification.Worker.Delivery;
using Reservely.Notification.Worker.Domain;

namespace Reservely.Notification.IntegrationTests.Infrastructure;

internal sealed class ScriptedSender(Func<EmailMessage, CancellationToken, Task<SendResult>> send) : IEmailSender
{
    public ScriptedSender(params SendOutcome[] outcomes) : this(Sequence(new Queue<SendOutcome>(outcomes))) { }

    private static Func<EmailMessage, CancellationToken, Task<SendResult>> Sequence(Queue<SendOutcome> outcomes) =>
        (_, _) => Task.FromResult(new SendResult(outcomes.Dequeue()));

    public List<EmailMessage> Calls { get; } = [];

    public Task<SendResult> SendAsync(EmailMessage message, CancellationToken ct)
    {
        Calls.Add(message);
        return send(message, ct);
    }
}
