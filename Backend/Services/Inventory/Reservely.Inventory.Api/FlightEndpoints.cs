using Microsoft.EntityFrameworkCore;
using Reservely.Inventory.Domain.Entities;
using Reservely.Inventory.Infrastructure.Messaging;
using Reservely.Inventory.Infrastructure.Persistence;

namespace Reservely.Inventory.Api;

internal static class FlightEndpoints
{
    internal sealed record Cabin(FlightClassType ClassType, int TotalSeats, decimal Price);
    internal sealed record FlightInput(string? Airline, string? FlightNumber, int DepartureLounge, int ArrivalLounge,
        DateTime DepartureTime, DateTime ArrivalTime, int DepartureAirportId, int ArrivalAirportId,
        FlightStatus Status, List<Cabin>? FlightClasses);

    internal sealed record FlightPatch(int? DepartureLounge, int? ArrivalLounge, DateTime? DepartureTime,
        DateTime? ArrivalTime, FlightStatus? Status, List<Cabin>? FlightClasses);

    public static void MapFlights(this WebApplication app)
    {
        var flights = app.MapGroup("/api/flight");
        flights.MapGet("/all", List);
        flights.MapGet("/searchAvailability", Search);
        flights.MapGet("/get/{id:int}", async Task<IResult> (int id, InventoryDbContext db, CancellationToken ct) =>
            await Read(db).SingleOrDefaultAsync(f => f.Id == id, ct) is { } f ? Results.Ok(Document(f)) : Results.NotFound());
        flights.MapPost("/create", Create).RequireAuthorization("InventoryWrite");
        flights.MapPatch("/update/{id:int}", Update).RequireAuthorization("InventoryWrite");
        flights.MapDelete("/delete/{id:int}", Delete).RequireAuthorization("InventoryWrite");
    }

    private static IQueryable<Flight> Read(InventoryDbContext db) => new FlightProjection(db).Read();

    internal static object Document(Flight f) => new
    {
        f.Id, f.Airline, f.FlightNumber, status = f.Status.ToString(), duration = f.Duration.ToString(@"hh\:mm"),
        f.DepartureLounge, f.ArrivalLounge,
        departureTime = DateTime.SpecifyKind(f.DepartureTime, DateTimeKind.Utc),
        arrivalTime = DateTime.SpecifyKind(f.ArrivalTime, DateTimeKind.Utc),
        departureAirport = f.DepartureAirport.Name, arrivalAirport = f.ArrivalAirport.Name,
        f.DepartureCity, f.DepartureCountry, f.ArrivalCity, f.ArrivalCountry, f.CreatedAt, f.UpdatedAt,
        flightClasses = f.FlightClasses.OrderBy(c => c.ClassType).Select(c => new { c.ClassType, c.TotalSeats, c.AvailableSeats, c.Price })
    };

    private static async Task<IResult> List(InventoryDbContext db, CancellationToken ct,
        int pageNumber = 1, int pageSize = 10, string? searchPhrase = null, string? sortBy = null, string? sortDirection = null)
    {
        if (pageSize is not (10 or 20 or 30) || pageNumber < 1 || pageNumber > int.MaxValue / pageSize ||
            sortBy is not (null or "Airline" or "FlightNumber" or "DepartureCountry" or "ArrivalCountry"))
            return Results.BadRequest();
        var query = Read(db);
        if (!string.IsNullOrWhiteSpace(searchPhrase))
        {
            var term = searchPhrase.ToLowerInvariant();
            query = query.Where(f => f.FlightNumber.ToLower().Contains(term) || f.Airline.ToLower().Contains(term)
                || f.DepartureAirport.Country.ToLower().Contains(term) || f.ArrivalAirport.Country.ToLower().Contains(term));
        }
        var count = await query.CountAsync(ct);
        System.Linq.Expressions.Expression<Func<Flight, string>> selector = sortBy switch
        {
            "Airline" => f => f.Airline,
            "DepartureCountry" => f => f.DepartureAirport.Country,
            "ArrivalCountry" => f => f.ArrivalAirport.Country,
            _ => f => f.FlightNumber
        };
        var sorted = sortBy == null ? query.OrderBy(f => f.Id) :
            sortDirection == "1" || string.Equals(sortDirection, "Descending", StringComparison.OrdinalIgnoreCase)
                ? query.OrderByDescending(selector) : query.OrderBy(selector);
        int skip = pageSize * (pageNumber - 1);
        var rows = await sorted.ThenBy(f => f.Id).Skip(skip).Take(pageSize).ToListAsync(ct);
        return Results.Ok(new { items = rows.Select(Document), totalItemsCount = count,
            totalPages = (int)Math.Ceiling((double)count / pageSize), itemsFrom = skip + 1, itemsTo = skip + pageSize });
    }

    private static async Task<IResult> Search(InventoryDbContext db, CancellationToken ct, string departureCountry,
        string arrivalCountry, string? departureCity, string? arrivalCity, DateTime? departureDate, int passengers = 1)
    {
        if (passengers <= 0) return Results.BadRequest();
        var date = (departureDate ?? DateTime.UtcNow).Date;
        var rows = await Read(db).Where(f => f.DepartureAirport.Country == departureCountry &&
            f.ArrivalAirport.Country == arrivalCountry && f.Status == FlightStatus.Scheduled &&
            (string.IsNullOrEmpty(departureCity) || f.DepartureAirport.City == departureCity) &&
            (string.IsNullOrEmpty(arrivalCity) || f.ArrivalAirport.City == arrivalCity) &&
            f.DepartureTime.Date == date && f.FlightClasses.Any(c => c.AvailableSeats >= passengers))
            .OrderBy(f => f.Id).ToListAsync(ct);
        return Results.Ok(rows.Select(Document));
    }

    private static bool Valid(FlightInput input) => input.DepartureLounge > 0 && input.ArrivalLounge > 0 &&
        input.DepartureTime != default && input.ArrivalTime > input.DepartureTime && Enum.IsDefined(input.Status) &&
        input.FlightClasses is { Count: > 0 and <= 3 } cabins &&
        cabins.All(c => c != null && Enum.IsDefined(c.ClassType) && c.TotalSeats >= 0 &&
            c.Price is >= 0 and <= 9999999999999999.99m && decimal.Round(c.Price, 2) == c.Price) &&
        cabins.DistinctBy(c => c.ClassType).Count() == cabins.Count;

    private static bool Apply(Flight f, FlightInput input, out FlightChange changes)
    {
        changes = f.Status != input.Status ? FlightChange.Status : FlightChange.None;
        if (f.DepartureTime != input.DepartureTime || f.ArrivalTime != input.ArrivalTime ||
            f.ArrivalLounge != input.ArrivalLounge || f.DepartureLounge != input.DepartureLounge)
            changes |= FlightChange.Edited;
        foreach (var current in f.FlightClasses.ToArray())
        {
            if (input.FlightClasses!.Any(c => c.ClassType == current.ClassType)) continue;
            if (current.AvailableSeats != current.TotalSeats) return false;
            changes |= FlightChange.Edited | FlightChange.Availability;
            f.FlightClasses.Remove(current);
        }
        foreach (var cabin in input.FlightClasses!)
        {
            var row = f.FlightClasses.SingleOrDefault(c => c.ClassType == cabin.ClassType);
            if (row == null || row.TotalSeats != cabin.TotalSeats)
                changes |= FlightChange.Edited | FlightChange.Availability;
            else if (row.Price != cabin.Price)
                changes |= FlightChange.Edited;
            if (row == null)
            {
                row = new FlightClass { ClassType = cabin.ClassType };
                f.FlightClasses.Add(row);
            }
            int allocated = row.TotalSeats - row.AvailableSeats;
            if (allocated > cabin.TotalSeats) return false;
            row.TotalSeats = cabin.TotalSeats;
            row.AvailableSeats = cabin.TotalSeats - allocated;
            row.Price = cabin.Price;
        }
        f.DepartureTime = input.DepartureTime;
        f.ArrivalTime = input.ArrivalTime;
        f.DepartureLounge = input.DepartureLounge;
        f.ArrivalLounge = input.ArrivalLounge;
        f.Status = input.Status;
        return true;
    }

    private static async Task<IResult> Create(FlightInput input, InventoryDbContext db, CancellationToken ct)
    {
        if (!Valid(input) || string.IsNullOrWhiteSpace(input.Airline) || string.IsNullOrWhiteSpace(input.FlightNumber) ||
            await db.Airports.CountAsync(a => a.Id == input.DepartureAirportId || a.Id == input.ArrivalAirportId, ct) != 2)
            return Results.BadRequest();
        var f = new Flight { Airline = input.Airline, FlightNumber = input.FlightNumber,
            DepartureAirportId = input.DepartureAirportId, ArrivalAirportId = input.ArrivalAirportId };
        Apply(f, input, out _);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Flights.Add(f);
        await new FlightEventWriter(db).SaveFlightAsync(f, FlightChange.Published, ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/flight/get/{f.Id}", (object?)null);
    }

    private static async Task<IResult> Update(int id, FlightPatch patch, InventoryDbContext db, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockFlightAsync(id, ct);
        var f = await db.Flights.Include(x => x.FlightClasses).SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (f == null) return Results.NotFound();
        var input = new FlightInput(f.Airline, f.FlightNumber,
            patch.DepartureLounge ?? f.DepartureLounge, patch.ArrivalLounge ?? f.ArrivalLounge,
            patch.DepartureTime ?? f.DepartureTime, patch.ArrivalTime ?? f.ArrivalTime,
            f.DepartureAirportId, f.ArrivalAirportId, patch.Status ?? f.Status,
            patch.FlightClasses ?? f.FlightClasses.Select(c => new Cabin(c.ClassType, c.TotalSeats, c.Price)).ToList());
        if (!Valid(input)) return Results.BadRequest();
        if ((f.DepartureTime != input.DepartureTime || f.ArrivalTime != input.ArrivalTime || f.Status != input.Status ||
            f.ArrivalLounge != input.ArrivalLounge || f.DepartureLounge != input.DepartureLounge) &&
            await db.SeatHolds.AnyAsync(h => h.FlightId == id && h.State == HoldState.Active, ct))
            return Results.Conflict(new { code = "active_holds" });
        if (!Apply(f, input, out var changes)) return Results.Conflict(new { code = "allocated_capacity" });
        if (changes == FlightChange.None) return Results.NoContent();
        f.UpdatedAt = DateTime.UtcNow;
        await new FlightEventWriter(db).SaveFlightAsync(f, changes, ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Delete(int id, InventoryDbContext db, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockFlightAsync(id, ct);
        var f = await db.Flights.SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (f == null) return Results.NotFound();
        if (await db.SeatHolds.AnyAsync(h => h.FlightId == id && h.State == HoldState.Active, ct))
            return Results.Conflict(new { code = "active_holds" });
        f.IsDeleted = true;
        await new FlightEventWriter(db).SaveFlightAsync(f, FlightChange.Edited, ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }
}
