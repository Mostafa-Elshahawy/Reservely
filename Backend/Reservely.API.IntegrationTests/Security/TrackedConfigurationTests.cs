using System.Text.Json;

namespace Reservely.API.IntegrationTests.Security;

public sealed class TrackedConfigurationTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Fact]
    public void DevelopmentSettings_DoNotContainDatabaseOrJwtSecrets()
    {
        var path = Path.Combine(
            RepositoryRoot,
            "Backend",
            "Reservely.API",
            "appsettings.Development.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));

        var root = document.RootElement;
        Assert.False(
            root.TryGetProperty("ConnectionStrings", out var connectionStrings) &&
            connectionStrings.TryGetProperty("ReservelyDB", out _));
        Assert.False(
            root.TryGetProperty("Jwt", out var jwt) &&
            jwt.TryGetProperty("Secret", out _));
    }

    [Fact]
    public void Compose_UsesEnvironmentSubstitutionForDatabasePassword()
    {
        var path = Path.Combine(
            RepositoryRoot,
            "Backend",
            "Reservely.API",
            "docker-compose.yml");
        var compose = File.ReadAllText(path);
        var passwordLine = compose.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Single(line => line.TrimStart().StartsWith("SA_PASSWORD:", StringComparison.Ordinal));
        var configuredValue = passwordLine.Split(':', 2)[1].Trim();

        Assert.Contains("${MSSQL_SA_PASSWORD", compose, StringComparison.Ordinal);
        Assert.StartsWith("${MSSQL_SA_PASSWORD", configuredValue, StringComparison.Ordinal);
    }

    [Fact]
    public void EnvironmentExample_ContainsPlaceholdersOnly()
    {
        var path = Path.Combine(
            RepositoryRoot,
            "Backend",
            "Reservely.API",
            ".env.example");
        var values = File.ReadAllLines(path)
            .Where(line => !string.IsNullOrWhiteSpace(line) && !line.TrimStart().StartsWith('#'))
            .Select(line => line.Split('=', 2))
            .ToDictionary(parts => parts[0], parts => parts[1]);

        Assert.Contains("MSSQL_SA_PASSWORD", values.Keys);
        Assert.Contains("ConnectionStrings__ReservelyDB", values.Keys);
        Assert.Contains("Jwt__Secret", values.Keys);
        Assert.All(values.Values, value =>
            Assert.Contains("replace", value, StringComparison.OrdinalIgnoreCase));
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "global.json")) &&
                Directory.Exists(Path.Combine(directory.FullName, "Backend")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root.");
    }
}
