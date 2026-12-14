using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Inventory.Domain.Entities;
using Reservely.Inventory.Infrastructure.Persistence;
using Xunit;

namespace Reservely.Inventory.IntegrationTests;

public sealed class ExportTests
{
    private sealed record Row(int Id);
    private sealed record Page(Row[] Items, string? NextCursor);

    [Fact]
    public async Task ExportHasSeparateCredentialAndStableUpperBound()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new InventoryFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        Flight Sample(int id) => new() { Id = id, Airline = "Air", FlightNumber = $"A{id}",
            DepartureAirportId = 1, ArrivalAirportId = 2, IsDeleted = id == 2 };
        db.AddRange(Sample(1), Sample(2), Sample(3), Sample(5));
        await db.SaveChangesAsync(ct);
        const string path = "/internal/flights/export";
        client.DefaultRequestHeaders.Add("X-Inventory-Key", factory.ReservationKey);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path, ct)).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Inventory-Key");
        client.DefaultRequestHeaders.Add("X-Inventory-Key", factory.ExportKey);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path + "?cursor=invalid", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path + "?pageSize=501", ct)).StatusCode);
        var first = await client.GetFromJsonAsync<Page>(path + "?pageSize=2", ct);
        Assert.Equal([1, 3], first!.Items.Select(i => i.Id));
        Assert.NotNull(first.NextCursor);
        db.Add(Sample(6));
        await db.SaveChangesAsync(ct);
        var last = await client.GetFromJsonAsync<Page>(path + "?pageSize=500&cursor=" + first.NextCursor, ct);
        Assert.Equal(5, Assert.Single(last!.Items).Id);
        Assert.Null(last.NextCursor);
    }
}
