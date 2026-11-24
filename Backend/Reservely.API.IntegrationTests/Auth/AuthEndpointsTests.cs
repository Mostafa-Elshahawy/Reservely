using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Reservely.API.IntegrationTests.Infrastructure;

namespace Reservely.API.IntegrationTests.Auth;

public sealed class AuthEndpointsTests(ReservelyApiFactory factory)
    : IClassFixture<ReservelyApiFactory>, IAsyncLifetime
{
    private const string Password = "Test123!";

    [Fact]
    public async Task Register_ValidUser_ReturnsTokenAndUser()
    {
        var email = TestData.UniqueEmail("register");
        using var client = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;

        using var response = await client.PostAsJsonAsync("/api/auth/register", new
        {
            firstName = "Test",
            lastName = "User",
            email,
            password = Password
        }, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("token").GetString()));
        Assert.Equal(email, body.RootElement.GetProperty("user").GetProperty("email").GetString());
    }

    [Fact]
    public async Task Login_RegisteredUser_ReturnsToken()
    {
        var email = TestData.UniqueEmail("login");
        using var client = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;

        using var registerResponse = await client.PostAsJsonAsync("/api/auth/register", new
        {
            firstName = "Login",
            lastName = "User",
            email,
            password = Password
        }, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, registerResponse.StatusCode);

        using var loginResponse = await client.PostAsJsonAsync("/api/auth/login", new
        {
            email,
            password = Password
        }, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

        using var body = JsonDocument.Parse(
            await loginResponse.Content.ReadAsStringAsync(cancellationToken));
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("token").GetString()));
    }

    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
