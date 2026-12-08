using Reservely.ArchitectureTests.Infrastructure;

namespace Reservely.ArchitectureTests;

public sealed class DatabaseOwnershipTests
{
    [Theory]
    [InlineData("Auth")]
    [InlineData("Inventory")]
    [InlineData("Reservation")]
    public void OwnerHasDomainAndInfrastructureProjects(string owner)
    {
        var ownerRoot = Path.Combine(RepositoryPaths.Backend, "Services", owner);
        var domainProject = Path.Combine(
            ownerRoot,
            $"Reservely.{owner}.Domain",
            $"Reservely.{owner}.Domain.csproj");
        var infrastructureProject = Path.Combine(
            ownerRoot,
            $"Reservely.{owner}.Infrastructure",
            $"Reservely.{owner}.Infrastructure.csproj");

        Assert.True(File.Exists(domainProject), $"Missing owner project: {domainProject}");
        Assert.True(
            File.Exists(infrastructureProject),
            $"Missing owner project: {infrastructureProject}");
    }
}
