using Microsoft.EntityFrameworkCore;
using Reservely.Inventory.Infrastructure.Persistence;
using Reservely.Reservation.Infrastructure.Persistence;
using Reservely.ArchitectureTests.Infrastructure;

namespace Reservely.ArchitectureTests;

public class MessagingStorageTests
{
    [Fact]
    public void SixExplicitV1Routes()
    {
        Assert.Equal(6, Reservely.Contracts.EventRoutes.All.Count);
    }

    [Fact]
    public void OwnersHaveSeparateJournals()
    {
        using var inventory = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
            .UseSqlServer("Server=unused;Database=ModelOnly;Integrated Security=true").Options);
        using var reservation = new ReservationDbContext(new DbContextOptionsBuilder<ReservationDbContext>()
            .UseSqlServer("Server=unused;Database=ModelOnly;Integrated Security=true").Options);
        foreach (var (db, owner) in new (DbContext, string)[] { (inventory, "Inventory"), (reservation, "Reservation") })
        {
            var tables = db.Model.GetEntityTypes().Select(t => t.GetTableName());
            Assert.Contains(owner + "OutboxMessages", tables);
            Assert.Contains(owner + "InboxMessages", tables);
            Assert.False(db.Database.HasPendingModelChanges());
        }
    }
}
