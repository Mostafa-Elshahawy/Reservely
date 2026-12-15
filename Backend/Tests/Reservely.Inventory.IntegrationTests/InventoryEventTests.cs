using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Contracts;
using Reservely.Gateway.IntegrationTests.Infrastructure;
using Reservely.Inventory.Infrastructure.Holds;
using Reservely.Inventory.Infrastructure.Persistence;
using Xunit;

namespace Reservely.Inventory.IntegrationTests;

[Collection(nameof(FlightFixture))]
public sealed class InventoryEventTests(FlightFixture factory) : IClassFixture<FlightFixture>, IAsyncLifetime
{
    private readonly CancellationToken ct = TestContext.Current.CancellationToken;
    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private HttpClient Admin()
    {
        var client = factory.NewInventoryClient();
        client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("Admin", write: true);
        return client;
    }

    [Fact]
    public async Task NoOpPreservesTimestampAndPublicShape()
    {
        using var client = Admin();
        var id = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(1));
        var patch = new { departureLounge = 3, flightClasses = new[] { new { classType = 0, totalSeats = 20, price = 125.5m } } };
        using var response = await client.PatchAsJsonAsync($"/api/flight/update/{id}", patch, ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var flight = await client.GetFromJsonAsync<JsonElement>($"/api/flight/get/{id}", ct);
        Assert.False(flight.TryGetProperty("revision", out _));
        Assert.False(flight.TryGetProperty("isDeleted", out _));
        Assert.Equal(JsonValueKind.Null, flight.GetProperty("updatedAt").ValueKind);
    }

    private async Task<JsonElement> CheckSnapshot(long revision, params string[] types)
    {
        using var scope = factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        using var export = factory.NewInventoryClient();
        export.DefaultRequestHeaders.Add("X-Inventory-Key", scope.ServiceProvider.GetRequiredService<IConfiguration>()["Internal:ExportKey"]);
        var page = await export.GetFromJsonAsync<JsonElement>("/internal/flights/export?includeDeleted=true", ct);
        var document = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(revision, document.GetProperty("revision").GetInt64());
        var rows = await db.OutboxMessages.Where(m => m.AggregateRevision == revision).ToListAsync(ct);
        Assert.Equal(types.Order(), rows.Select(m => m.EventType).Order());
        Assert.Equal(types.Length, rows.Select(m => m.MessageId).Distinct().Count());
        foreach (var row in rows)
            Assert.True(JsonElement.DeepEquals(document, EventCodec.Decode(row.Payload).Data));
        return document;
    }

    [Fact]
    public async Task AdministrativeChangesShareOneFinalSnapshotPerRevision()
    {
        using var client = Admin();
        var departureTime = DateTime.UtcNow.AddDays(2);
        static object[] Cabins(int totalSeats, decimal price) =>
            [new { classType = 1, totalSeats = 10, price = 250m }, new { classType = 0, totalSeats, price }];
        using var created = await client.PostAsJsonAsync("/api/flight/create", new
        {
            airline = "Air", flightNumber = "A1", departureLounge = 1, arrivalLounge = 2,
            departureTime, arrivalTime = departureTime.AddHours(2), departureAirportId = 1, arrivalAirportId = 2,
            flightClasses = Cabins(20, 100)
        }, ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var initial = await CheckSnapshot(1, "FlightPublishedV1");
        var id = initial.GetProperty("id").GetInt32();
        Assert.Equal($"/api/flight/get/{id}", created.Headers.Location!.ToString());
        Assert.Equal([0, 1], initial.GetProperty("flightClasses").EnumerateArray().Select(c => c.GetProperty("classType").GetInt32()));
        async Task Patch(object patch)
        {
            using var response = await client.PatchAsJsonAsync($"/api/flight/update/{id}", patch, ct);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
        await Patch(new { flightClasses = Cabins(20, 100) });
        await CheckSnapshot(1, "FlightPublishedV1");
        await Patch(new { status = 1 });
        await CheckSnapshot(2, "FlightStatusChangedV1");
        await Patch(new { flightClasses = Cabins(20, 101.25m) });
        var priced = await CheckSnapshot(3, "FlightUpdatedV1");
        Assert.Equal(101.25m, priced.GetProperty("flightClasses")[0].GetProperty("price").GetDecimal());
        await Patch(new { status = 0, flightClasses = Cabins(22, 101.25m) });
        var combined = await CheckSnapshot(4, "FlightUpdatedV1", "FlightStatusChangedV1", "InventoryChangedV1");
        Assert.Equal("Scheduled", combined.GetProperty("status").GetString());
        Assert.Equal(22, combined.GetProperty("flightClasses")[0].GetProperty("availableSeats").GetInt32());
        await Patch(new { flightClasses = new[] { new { classType = 0, totalSeats = 22, price = 101.25m } } });
        await CheckSnapshot(5, "FlightUpdatedV1", "InventoryChangedV1");
    }

    [Fact]
    public async Task ReleaseAfterSoftDeleteProducesNewerTombstone()
    {
        using var client = Admin();
        var id = await factory.SeedFlightAsync(DateTime.UtcNow.AddDays(1));
        using var scope = factory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<HoldStore>();
        var request = new CreateHold(Guid.NewGuid(), id, "economy", 2, 125.50m, DateTime.UtcNow.AddMinutes(3));
        var hold = await store.CreateAsync(request, ct);
        var allocation = await CheckSnapshot(1, "InventoryChangedV1");
        Assert.Equal(18, allocation.GetProperty("flightClasses")[0].GetProperty("availableSeats").GetInt32());
        await store.TransitionAsync(hold.HoldId!.Value, request.ReservationId, "confirm", ct);
        using var deleted = await client.DeleteAsync($"/api/flight/delete/{id}", ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await CheckSnapshot(2, "FlightUpdatedV1");
        for (int i = 0; i < 2; i++)
            await store.TransitionAsync(hold.HoldId.Value, request.ReservationId, "cancellation", ct);
        var release = await CheckSnapshot(3, "InventoryChangedV1");
        Assert.True(release.GetProperty("isDeleted").GetBoolean());
        Assert.Equal(3, release.EnumerateObject().Count());
        Assert.Equal(20, await factory.AvailableAsync());

        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var events = await db.OutboxMessages.OrderBy(m => m.AggregateRevision).ToArrayAsync(ct);
        Assert.Equal(3, events.Length);
        JsonElement? current = null;
        foreach (int revision in new[] { 3, 1, 3, 2 })
        {
            var data = EventCodec.Decode(events[revision - 1].Payload).Data;
            if (data.GetProperty("revision").GetInt64() > (current?.GetProperty("revision").GetInt64() ?? -1))
                current = data;
        }
        Assert.True(JsonElement.DeepEquals(release, current!.Value));
    }
}

public sealed class HoldEventTests : HoldFixture
{
    [Theory]
    [InlineData("abandonment")]
    [InlineData("expire")]
    [InlineData("cancellation")]
    public async Task OnlyAllocationAndRestorationEmitEvents(string reason)
    {
        var request = Request;
        var hold = await Store.CreateAsync(request, Ct);
        var id = hold.HoldId!.Value;
        await Store.CreateAsync(request, Ct);
        Assert.Equal("sold_out", (await Store.CreateAsync(Request, Ct)).Code);
        if (reason == "cancellation") await Store.TransitionAsync(id, request.ReservationId, "confirm", Ct);
        if (reason == "expire") Clock.Now = hold.ExpiresAtUtc!.Value;
        for (int i = 0; i < 2; i++)
        {
            if (reason == "expire") await Store.ExpireAsync(Ct);
            else await Store.TransitionAsync(id, request.ReservationId, reason, Ct);
        }
        var rows = await Db.OutboxMessages.OrderBy(m => m.AggregateRevision).ToArrayAsync(Ct);
        Assert.Equal([1L, 2L], rows.Select(m => m.AggregateRevision));
        Assert.All(rows, row => Assert.Equal("InventoryChangedV1", row.EventType));
        var envelopes = rows.Select(row => EventCodec.Decode(row.Payload)).ToArray();
        Assert.All(envelopes, e => Assert.Equal(request.ReservationId.ToString(), e.CorrelationId));
        Assert.Equal([0, 2], envelopes.Select(e => e.Data.GetProperty("flightClasses")[0].GetProperty("availableSeats").GetInt32()));
        var cause = envelopes[1].CausationId;
        Assert.NotEqual(envelopes[0].CausationId, cause);
        if (reason == "expire") Assert.Equal(id, cause);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedOutboxInsertRollsBackSeatsRevisionAndHold(bool restoring)
    {
        var request = Request;
        var hold = restoring ? await Store.CreateAsync(request, Ct) : null;
        await Db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER FailCapture BEFORE INSERT ON InventoryOutboxMessages
            BEGIN SELECT RAISE(ABORT, 'injected'); END
            """, Ct);
        if (restoring)
            await Assert.ThrowsAsync<DbUpdateException>(() =>
                Store.TransitionAsync(hold!.HoldId!.Value, request.ReservationId, "abandonment", Ct));
        else
            await Assert.ThrowsAsync<DbUpdateException>(() => Store.CreateAsync(request, Ct));
        Db.ChangeTracker.Clear();
        Assert.Equal(restoring ? "active" : null, (await Store.LookupAsync(request.ReservationId, Ct))?.State);
        Assert.Equal(restoring ? 0 : 2, (await Db.FlightClasses.SingleAsync(Ct)).AvailableSeats);
        Assert.Equal(restoring ? 1L : 0L, (await Db.Flights.SingleAsync(Ct)).Revision);
        Assert.Equal(restoring ? 1 : 0, await Db.OutboxMessages.CountAsync(Ct));
    }
}
