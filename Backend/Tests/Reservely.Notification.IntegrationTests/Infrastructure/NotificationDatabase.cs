using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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

    public IInterceptor[] Interceptors { get; set; } = [];

    public NotificationDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<NotificationDbContext>().UseSqlite(connection)
            .AddInterceptors(Interceptors).Options);

    public void Dispose() => connection.Dispose();
}
