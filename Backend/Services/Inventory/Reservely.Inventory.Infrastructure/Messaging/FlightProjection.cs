using Microsoft.EntityFrameworkCore;
using Reservely.Contracts;
using Reservely.Inventory.Domain.Entities;
using Reservely.Inventory.Infrastructure.Persistence;

namespace Reservely.Inventory.Infrastructure.Messaging;

public sealed class FlightProjection(InventoryDbContext db)
{
    public IQueryable<Flight> Read(bool includeDeleted = false)
    {
        var flights = db.Flights.AsNoTracking();
        if (!includeDeleted) flights = flights.Where(f => !f.IsDeleted);
        return flights.Include(f => f.DepartureAirport).Include(f => f.ArrivalAirport).Include(f => f.FlightClasses);
    }

    public async Task<FlightSnapshotV1> LoadAsync(int id, CancellationToken ct) =>
        Document(await Read(includeDeleted: true).SingleAsync(f => f.Id == id, ct));

    public static FlightSnapshotV1 Document(Flight f) => f.IsDeleted
        ? new FlightTombstoneV1(f.Id, f.Revision)
        : new FlightDocumentV1(f.Id, f.Revision, f.Airline, f.FlightNumber, f.Status.ToString(), f.Duration.ToString(@"hh\:mm"),
            f.DepartureLounge, f.ArrivalLounge, Utc(f.DepartureTime), Utc(f.ArrivalTime),
            f.DepartureAirport.Name, f.ArrivalAirport.Name, f.DepartureCity, f.DepartureCountry,
            f.ArrivalCity, f.ArrivalCountry, Utc(f.CreatedAt), f.UpdatedAt is { } updated ? Utc(updated) : null,
            [.. f.FlightClasses.OrderBy(c => c.ClassType)
                .Select(c => new FlightCabinV1((int)c.ClassType, c.TotalSeats, c.AvailableSeats, c.Price))]);

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
