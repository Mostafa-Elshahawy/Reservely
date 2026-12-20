using System.Runtime.CompilerServices;

namespace Reservely.Notification.IntegrationTests.Infrastructure;

internal sealed class NotificationFactAttribute : FactAttribute
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("NOTIFICATION_CI") == "1" &&
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true";

    public NotificationFactAttribute([CallerFilePath] string? sourceFilePath = null,
        [CallerLineNumber] int sourceLineNumber = 0) : base(sourceFilePath, sourceLineNumber)
    {
        if (!Enabled) Skip = "Requires isolated Notification CI SQL Server and RabbitMQ.";
    }
}
