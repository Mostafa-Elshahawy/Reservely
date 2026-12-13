using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Reservely.Auth.IntegrationTests;

public sealed class RoleTests : AuthHttpTest
{
    private Task<HttpResponseMessage> Change(string email, string role, bool assign = true) =>
        Client.SendAsync(new HttpRequestMessage(assign ? HttpMethod.Post : HttpMethod.Delete,
            assign ? "/api/users/assignRole" : "/api/users/unassignRole")
        {
            Content = JsonContent.Create(new { userEmail = email, userRole = role })
        }, Ct);

    [Fact]
    public async Task AdminOnlyRoleChanges()
    {
        const string other = "other@example.test";
        Assert.Equal(HttpStatusCode.Unauthorized, (await Change(Email, "Admin")).StatusCode);
        await Authenticate(await Register());
        Assert.Equal(HttpStatusCode.Forbidden, (await Change(Email, "Admin")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client.GetAsync("/api/users/users", Ct)).StatusCode);
        await InScope(async (db, manager) =>
            Assert.True((await manager.AddToRoleAsync(await db.Users.SingleAsync(Ct), "Admin")).Succeeded));
        Assert.Equal(HttpStatusCode.Forbidden, (await Change(Email, "Admin")).StatusCode);
        await Authenticate(await Login());
        var device = Cookie(await Register(other));
        var another = Cookie(await Login(other));
        Assert.Equal(HttpStatusCode.BadRequest, (await Change(other, "Unknown")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Change("absent@example.test", "Admin")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Change(other, "Admin")).StatusCode);
        var users = await Client.GetFromJsonAsync<JsonElement[]>("/api/users/users", Ct);
        Assert.Equal(2, users!.Length);
        Assert.All(users, u => Assert.Contains("Admin", u.GetProperty("roles").EnumerateArray().Select(r => r.GetString())));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Session(device)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Session(another)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Change(other, "Admin", false)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Change(other, "User", false)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(other)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Change(Email, "Admin", false)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client.GetAsync("/api/users/users", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Change(Email, "Admin")).StatusCode);
    }
}
