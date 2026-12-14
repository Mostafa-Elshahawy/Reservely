using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Reservely.Reservation.IntegrationTests.Infrastructure;
using Reservely.Auth.IntegrationTests;
using Reservely.Gateway.IntegrationTests.Infrastructure;

namespace Reservely.Gateway.IntegrationTests;

public sealed class AuthCutoverTests
{
    [Fact]
    public async Task GatewayBookingWithRealAuth()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new SqliteConnection("Data Source=:memory:");
        await db.OpenAsync(ct);
        await using var auth = new AuthFactory(db);
        auth.UseKestrel(0);
        using var authClient = auth.CreateClient();
        await using var backend = new ReservationFactory { AuthAddress = authClient.BaseAddress };
        backend.UseKestrel(0);
        await backend.InitializeAsync();
        using var backendClient = backend.CreateClient();
        await using var gateway = new ReservelyGatewayFactory(backendClient.BaseAddress!, auth: authClient.BaseAddress, inventory: backend.InventoryClient.BaseAddress)
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("Jwt:Issuer", "https://gateway.test");
                builder.UseSetting("Jwt:Audience", "reservely-test");
            });
        gateway.UseKestrel(0);
        gateway.ClientOptions.HandleCookies = false;
        using var client = gateway.CreateClient();
        client.DefaultRequestHeaders.Add("X-Reservely-Request", "1");

        foreach (var path in new[] { "/.well-known/openid-configuration", "/.well-known/jwks.json",
                     "/api/flight/searchAvailability?departureCountry=Egypt&arrivalCountry=UK&departureCity=Cairo&arrivalCity=London" })
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path, ct)).StatusCode);

        async Task<(string Id, string Cookie)> Register(string email)
        {
            using var response = await client.PostAsJsonAsync("/api/auth/register",
                new { firstName = "Test", lastName = "User", email, password = "Password123!" }, ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            client.DefaultRequestHeaders.Authorization = new("Bearer", json.GetProperty("token").GetString());
            return (json.GetProperty("user").GetProperty("id").GetString()!,
                Assert.Single(response.Headers.GetValues("Set-Cookie"),
                    h => Microsoft.Net.Http.Headers.SetCookieHeaderValue.Parse(h).Path == "/api/auth").Split(';')[0]);
        }

        var owner = await Register("owner@example.test");
        var flightId = await backend.SeedFlightAsync(DateTime.UtcNow.AddDays(3));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/reservations")
        {
            Content = JsonContent.Create(new { numberOfSeats = 1, flightId, flightClassType = 0, expectedPrice = 125.50m })
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var booking = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.Created, booking.StatusCode);
        var id = await backend.GetReservationIdForUserAsync(owner.Id);

        Assert.Equal($"/api/reservations/{id}", booking.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(booking.Headers.Location, ct)).StatusCode);
        using var replay = new HttpRequestMessage(HttpMethod.Post, "/api/reservations")
        {
            Content = JsonContent.Create(new { numberOfSeats = 1, flightId, flightClassType = 0, expectedPrice = 125.50m })
        };
        replay.Headers.Add("Idempotency-Key", request.Headers.GetValues("Idempotency-Key"));
        Assert.Equal(booking.Headers.Location, (await client.SendAsync(replay, ct)).Headers.Location);
        using var cancel = new HttpRequestMessage(HttpMethod.Patch, $"/api/reservations/{id}/cancel");
        cancel.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(cancel, ct)).StatusCode);
        Assert.Equal(20, await backend.AvailableAsync());

        var other = await Register("other@example.test");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/admin/reservations", ct)).StatusCode);
        Assert.Equal("[]", await client.GetStringAsync("/api/reservations", ct));
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/reservations/{id}", ct)).StatusCode);

        client.DefaultRequestHeaders.Authorization = null;
        client.DefaultRequestHeaders.Add("Cookie", other.Cookie);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/logout", null, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/auth/refresh", null, ct)).StatusCode);
    }
}
