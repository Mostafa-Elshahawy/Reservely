using Reservely.Messaging;
using Microsoft.EntityFrameworkCore;
using Reservely.Inventory.Domain.Entities;

namespace Reservely.Inventory.Infrastructure.Persistence;

public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options)
    : DbContext(options)
{
    public DbSet<Airport> Airports => Set<Airport>();
    public DbSet<Flight> Flights => Set<Flight>();
    public DbSet<FlightClass> FlightClasses => Set<FlightClass>();

    public DbSet<SeatHold> SeatHolds => Set<SeatHold>();

    // All allocation, release and administration paths acquire the same parent lock first.
    public async Task LockFlightAsync(int id, CancellationToken ct)
    {
        if (Database.IsSqlServer())
            await Database.ExecuteSqlInterpolatedAsync($"""
                SELECT Id FROM [inventory].[Flights] WITH (UPDLOCK, HOLDLOCK) WHERE Id = {id};
                SELECT Id FROM [inventory].[FlightClasses] WITH (UPDLOCK, HOLDLOCK) WHERE FlightId = {id};
                """, ct);
    }

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(InventoryPersistence.Schema);
        modelBuilder.AddJournals("Inventory", InventoryPersistence.Schema);

        modelBuilder.Entity<SeatHold>(entity =>
        {
            entity.ToTable("SeatHolds", InventoryPersistence.Schema,
                table => table.HasCheckConstraint("CK_Hold_Quantity", "[SeatCount] > 0"));
            entity.HasKey(h => h.ReservationId);
            entity.Property(h => h.ReservationId).ValueGeneratedNever();
            entity.Property(h => h.ExpectedPrice).HasPrecision(18, 2);
            entity.HasIndex(h => h.HoldId).IsUnique();
            entity.HasIndex(h => new { h.State, h.ExpiresAtUtc, h.ReservationId });
            entity.HasIndex(h => new { h.FlightId, h.State });
        });

        modelBuilder.Entity<Airport>().ToTable("Airports", InventoryPersistence.Schema);
        modelBuilder.Entity<Flight>(entity =>
        {
            entity.ToTable("Flights", InventoryPersistence.Schema);
            entity.HasOne(flight => flight.DepartureAirport)
                .WithMany()
                .HasForeignKey(flight => flight.DepartureAirportId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(flight => flight.ArrivalAirport)
                .WithMany()
                .HasForeignKey(flight => flight.ArrivalAirportId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<FlightClass>(entity =>
        {
            entity.ToTable("FlightClasses", InventoryPersistence.Schema, table =>
                table.HasCheckConstraint("CK_Class_Capacity", "[AvailableSeats] >= 0 AND [AvailableSeats] <= [TotalSeats]"));
            entity.HasIndex(c => new { c.FlightId, c.ClassType }).IsUnique();
            entity.HasOne(flightClass => flightClass.Flight)
                .WithMany(flight => flight.FlightClasses)
                .HasForeignKey(flightClass => flightClass.FlightId);
        });
    }
}
