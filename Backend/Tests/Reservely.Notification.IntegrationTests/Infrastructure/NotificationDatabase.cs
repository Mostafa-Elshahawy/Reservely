using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Reservely.Notification.Worker.Persistence;

namespace Reservely.Notification.IntegrationTests.Infrastructure;

internal sealed class NotificationDatabase : IDbContextFactory<NotificationDbContext>, IDisposable
{
    private readonly SqliteConnection connection = new("Data Source=:memory:");

    public NotificationDatabase()
    {
        connection.Open();
        using var db = CreateDbContext();
        db.Database.EnsureCreated();
    }

    public NotificationDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<NotificationDbContext>().UseSqlite(connection).Options);

    public void Dispose() => connection.Dispose();
}
