using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Gateway.IntegrationTests.Infrastructure;
using Reservely.Inventory.Infrastructure.Persistence;
using Reservely.Reservation.Domain.Entities;
using Reservely.Reservation.Infrastructure.Persistence;
using Reservely.Reservation.IntegrationTests.Infrastructure;
using Reservely.Search.Api.Domain;
using Reservely.Search.IntegrationTests.Infrastructure;

namespace Reservely.Gateway.IntegrationTests;

public class StaleSearchBookingTests
{
    [SearchFact]
    public async Task StaleFareCannotBook()
    {
        await using var cluster = new SearchClusterFixture();
        var ct = cluster.Token;
        await using var factory = new ReservationFactory();
        await factory.InitializeAsync();
        var departure = DateTime.UtcNow.AddDays(3);
        var id = await factory.SeedFlightAsync(departure);
        await using var scope = factory.InventoryServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var flight = await db.Flights.Include(f => f.DepartureAirport).Include(f => f.ArrivalAirport)
            .Include(f => f.FlightClasses).SingleAsync(f => f.Id == id, ct);
        var cabin = Assert.Single(flight.FlightClasses);
        cabin.TotalSeats = cabin.AvailableSeats = 1;
        await db.SaveChangesAsync(ct);

        using var export = factory.NewInventoryClient();
        export.DefaultRequestHeaders.Add("X-Inventory-Key", factory.ExportKey);
        await cluster.BuildFromInventoryAsync(export);
        var from = Place.From(flight.DepartureCountry, flight.DepartureCity).Id;
        var to = Place.From(flight.ArrivalCountry, flight.ArrivalCity).Id;
        var page = await cluster.PageAsync($"/api/search/flights?from={from}&to={to}&date={departure:yyyy-MM-dd}&passengers=1");
        var result = Assert.Single(page.Items);
        var offer = Assert.Single(result.Cabins);
        Assert.Equal(1, offer.AvailableSeats);
        var amount = decimal.Parse(offer.UnitPrice, CultureInfo.InvariantCulture);
        Assert.Equal(125.50m, amount);

        async Task<HttpResponseMessage> BookAsync(string subject, decimal price)
        {
            using var client = factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = StubUpstream.Bearer("User", subject: subject);
            client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
            return await client.PostAsJsonAsync("/api/reservations", new
            {
                result.FlightId, numberOfSeats = 1, flightClassType = offer.ClassType, expectedPrice = price
            }, ct);
        }

        async Task RejectAsync(string code)
        {
            using var response = await BookAsync("passenger", amount);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("code").GetString());
        }

        cabin.Price = amount + 10;
        await db.SaveChangesAsync(ct);
        await RejectAsync("price_changed");
        Assert.Equal(1, await factory.AvailableAsync());
        cabin.Price = amount;
        await db.SaveChangesAsync(ct);
        using var winner = await BookAsync("winner", amount);
        winner.EnsureSuccessStatusCode();
        Assert.Equal(0, await factory.AvailableAsync());
        await RejectAsync("sold_out");
        await using var reservations = factory.Services.CreateAsyncScope();
        var bookings = reservations.ServiceProvider.GetRequiredService<ReservationDbContext>();
        var confirmed = await bookings.Reservations.SingleAsync(r => r.ReservationStatus == ReservationStatus.Confirmed, ct);
        Assert.Equal("winner", confirmed.UserId);
    }
}
