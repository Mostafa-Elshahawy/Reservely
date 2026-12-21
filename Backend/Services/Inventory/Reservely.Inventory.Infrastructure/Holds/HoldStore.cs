using System.Text.Json;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Reservely.Inventory.Domain.Entities;
using Reservely.Inventory.Infrastructure.Messaging;
using Reservely.Inventory.Infrastructure.Persistence;

namespace Reservely.Inventory.Infrastructure.Holds;

public sealed record HoldSettings(int Minutes = 5, int ScanSeconds = 30);
public sealed record CreateHold(Guid ReservationId, int FlightId, string ClassCode, int SeatCount,
    decimal ExpectedPrice, DateTime AcceptBeforeUtc);

public sealed record FlightSnapshot(string Airline, string FlightNumber, string FlightStatusCode,
    int DepartureLounge, int ArrivalLounge, DateTime DepartureTime, DateTime ArrivalTime,
    string DepartureAirportName, string ArrivalAirportName, string DepartureCity, string DepartureCountry,
    string ArrivalCity, string ArrivalCountry)
{
    public static FlightSnapshot From(Flight flight) => new(flight.Airline, flight.FlightNumber, flight.Status.ToString(),
        flight.DepartureLounge, flight.ArrivalLounge, DateTime.SpecifyKind(flight.DepartureTime, DateTimeKind.Utc),
        DateTime.SpecifyKind(flight.ArrivalTime, DateTimeKind.Utc), flight.DepartureAirport.Name,
        flight.ArrivalAirport.Name, flight.DepartureCity, flight.DepartureCountry, flight.ArrivalCity, flight.ArrivalCountry);
}

public sealed record HoldResult(string State, string? Code = null, Guid ReservationId = default,
    Guid? HoldId = null, DateTime? ExpiresAtUtc = null, decimal? UnitPrice = null,
    FlightSnapshot? Snapshot = null, bool Created = false);

public sealed partial class HoldStore(InventoryDbContext db, TimeProvider clock, HoldSettings settings)
{
    private static readonly Meter Meter = new("Reservely.Inventory");
    private static readonly Counter<long> Holds = Meter.CreateCounter<long>("inventory.holds");
    private static void Count(string outcome) => Holds.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    private static HoldResult Result(SeatHold hold, bool created = false) =>
        new(hold.State.ToString().ToLowerInvariant(), hold.Rejection, hold.ReservationId,
            hold.State == HoldState.Rejected ? null : hold.HoldId,
            hold.ExpiresAtUtc is DateTime expires ? DateTime.SpecifyKind(expires, DateTimeKind.Utc) : null,
            hold.SnapshotJson == null ? null : hold.ExpectedPrice,
            hold.SnapshotJson == null ? null : JsonSerializer.Deserialize<FlightSnapshot>(hold.SnapshotJson), created);

    public async Task<HoldResult?> LookupAsync(Guid reservationId, CancellationToken ct)
    {
        var hold = await db.SeatHolds.AsNoTracking().SingleOrDefaultAsync(h => h.ReservationId == reservationId, ct);
        return hold == null ? null : Result(hold);
    }

    private async Task<DateTime> NowAsync(CancellationToken ct) => db.Database.IsSqlServer()
        ? await db.Database.SqlQueryRaw<DateTime>("SELECT SYSUTCDATETIME() AS [Value]").SingleAsync(ct)
        : clock.GetUtcNow().UtcDateTime;

    public async Task<HoldResult> CreateAsync(CreateHold command, CancellationToken ct)
    {
        FlightClassType? cabin = command.ClassCode switch
        {
            "economy" => FlightClassType.Economy,
            "business" => FlightClassType.Business,
            "first_class" => FlightClassType.FirstClass,
            _ => null
        };
        if (cabin == null || command.ReservationId == Guid.Empty || command.FlightId <= 0 ||
            command.SeatCount <= 0 || command.ExpectedPrice is < 0 or > 9999999999999999.99m ||
            decimal.Round(command.ExpectedPrice, 2) != command.ExpectedPrice ||
            command.AcceptBeforeUtc.Kind != DateTimeKind.Utc)
            return new("rejected", "invalid");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Transaction-scoped per-request locks avoid serializing unrelated missing GUIDs in an empty index.
        if (db.Database.IsSqlServer())
        {
            var resource = $"hold:{command.ReservationId:N}";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @rc int;
                EXEC @rc = sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive',
                    @LockOwner='Transaction', @LockTimeout=5000;
                IF @rc < 0 THROW 51000, 'Hold serialization timeout', 1;
                """, ct);
        }
        var prior = await db.SeatHolds.AsNoTracking().SingleOrDefaultAsync(h => h.ReservationId == command.ReservationId, ct);
        if (prior != null)
            return prior.FlightId == command.FlightId && prior.Cabin == cabin && prior.SeatCount == command.SeatCount &&
                   prior.ExpectedPrice == command.ExpectedPrice && prior.AcceptBeforeUtc == command.AcceptBeforeUtc
                ? Result(prior) : new("rejected", "key_conflict");

        var hold = new SeatHold
        {
            ReservationId = command.ReservationId, FlightId = command.FlightId, Cabin = cabin.Value,
            SeatCount = command.SeatCount, ExpectedPrice = command.ExpectedPrice, AcceptBeforeUtc = command.AcceptBeforeUtc
        };
        await db.LockFlightAsync(command.FlightId, ct);
        var flight = await db.Flights.AsNoTracking().Include(f => f.DepartureAirport).Include(f => f.ArrivalAirport)
            .Include(f => f.FlightClasses).SingleOrDefaultAsync(f => f.Id == command.FlightId && !f.IsDeleted, ct);
        var seats = flight?.FlightClasses.SingleOrDefault(c => c.ClassType == cabin);
        var now = await NowAsync(ct);
        if (now >= command.AcceptBeforeUtc) hold.Rejection = "request_expired";
        else if (flight == null) hold.Rejection = "not_found";
        else if (flight.Status != FlightStatus.Scheduled || seats == null) hold.Rejection = "unavailable";
        else if (flight.DepartureTime <= now.AddHours(4)) hold.Rejection = "cutoff";
        else if (seats.Price != command.ExpectedPrice) hold.Rejection = "price_changed";
        else if (await db.FlightClasses.Where(c => c.Id == seats.Id && c.AvailableSeats >= command.SeatCount)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.AvailableSeats, c => c.AvailableSeats - command.SeatCount), ct) != 1)
            hold.Rejection = "sold_out";
        else
        {
            hold.State = HoldState.Active;
            hold.ExpiresAtUtc = now.AddMinutes(settings.Minutes);
            hold.SnapshotJson = JsonSerializer.Serialize(FlightSnapshot.From(flight));
        }
        db.SeatHolds.Add(hold);
        if (hold.State == HoldState.Active)
            await new FlightEventWriter(db).SaveAvailabilityAsync(hold, ct);
        else
            await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        Count(hold.Rejection ?? "active");
        db.Entry(hold).State = EntityState.Detached;
        return Result(hold, hold.State == HoldState.Active);
    }
}
