using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Reservely.Inventory.IntegrationTests;

public sealed class TransitionTests : HoldFixture
{
    [Fact]
    public async Task OnlyCancellationCanReleaseConfirmedCapacity()
    {
        var h = await Store.CreateAsync(Request, Ct);
        var id = h.HoldId!.Value;
        Assert.Equal("not_found", (await Store.TransitionAsync(Guid.NewGuid(), h.ReservationId, "confirm", Ct)).Code);
        Assert.Equal("not_found", (await Store.TransitionAsync(id, Guid.NewGuid(), "confirm", Ct)).Code);
        Assert.Equal("not_confirmed", (await Store.TransitionAsync(id, h.ReservationId, "cancellation", Ct)).Code);
        for (int i = 0; i < 2; i++)
            Assert.Equal("confirmed", (await Store.TransitionAsync(id, h.ReservationId, "confirm", Ct)).State);
        Clock.Now = Clock.Now.AddMinutes(6);
        await Store.ExpireAsync(Ct);
        Assert.Equal("already_confirmed", (await Store.TransitionAsync(id, h.ReservationId, "abandonment", Ct)).Code);
        Assert.Equal(0, (await Db.FlightClasses.AsNoTracking().SingleAsync(Ct)).AvailableSeats);
        for (int i = 0; i < 2; i++)
            Assert.Equal("released", (await Store.TransitionAsync(id, h.ReservationId, "cancellation", Ct)).State);
        Assert.Equal(2, (await Db.FlightClasses.AsNoTracking().SingleAsync(Ct)).AvailableSeats);
    }

    [Fact]
    public async Task FailedRestorationRollsBackAndAnotherWorkerCanRecover()
    {
        var hold = await Store.CreateAsync(Request, Ct);
        Clock.Now = hold.ExpiresAtUtc!.Value;
        await Db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailRestore BEFORE UPDATE ON FlightClasses BEGIN SELECT RAISE(ABORT, 'injected'); END", Ct);
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => Store.ExpireAsync(Ct));
        Assert.Equal("active", (await Store.LookupAsync(hold.ReservationId, Ct))!.State);
        await Db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailRestore", Ct);
        var replacement = new Infrastructure.Holds.HoldStore(Db, Clock, new());
        await replacement.ExpireAsync(Ct);
        Assert.Equal(2, (await Db.FlightClasses.SingleAsync(Ct)).AvailableSeats);
        Assert.Equal("expired", (await Store.LookupAsync(hold.ReservationId, Ct))!.State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExactExpiryReturnsSeatsOnce(bool workerFirst)
    {
        var h = await Store.CreateAsync(Request, Ct);
        Clock.Now = h.ExpiresAtUtc!.Value;
        if (workerFirst) await Store.ExpireAsync(Ct);
        Assert.Equal("expired", (await Store.TransitionAsync(h.HoldId!.Value, h.ReservationId, "confirm", Ct)).Code);
        await Store.ExpireAsync(Ct);
        Assert.Equal("expired", (await Store.TransitionAsync(h.HoldId.Value, h.ReservationId, "abandonment", Ct)).State);
        Assert.Equal(2, (await Db.FlightClasses.SingleAsync(Ct)).AvailableSeats);
    }
}
