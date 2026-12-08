using Microsoft.EntityFrameworkCore;
using Reservely.Inventory.Domain.Entities;

namespace Reservely.Inventory.Infrastructure.Persistence;

public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options)
    : DbContext(options)
{
    public DbSet<Airport> Airports => Set<Airport>();
    public DbSet<Flight> Flights => Set<Flight>();
    public DbSet<FlightClass> FlightClasses => Set<FlightClass>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(InventoryPersistence.Schema);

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
            entity.ToTable("FlightClasses", InventoryPersistence.Schema);
            entity.HasOne(flightClass => flightClass.Flight)
                .WithMany(flight => flight.FlightClasses)
                .HasForeignKey(flightClass => flightClass.FlightId);
        });
    }
}
