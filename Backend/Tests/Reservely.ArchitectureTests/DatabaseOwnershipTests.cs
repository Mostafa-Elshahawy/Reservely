using Microsoft.EntityFrameworkCore;
using Reservely.Auth.Domain.Entities;
using Reservely.Auth.Infrastructure.Persistence;
using Reservely.ArchitectureTests.Infrastructure;

namespace Reservely.ArchitectureTests;

public sealed class DatabaseOwnershipTests
{
    [Fact]
    public void AuthContextOwnsOnlyAuthSchema()
    {
        var options = new DbContextOptionsBuilder<AuthDbContext>()
            .UseSqlServer(
                "Server=localhost;Database=ReservelyArchitecture;Trusted_Connection=True")
            .Options;

        using var context = new AuthDbContext(options);
        var entityTypes = context.Model.GetEntityTypes().ToArray();

        Assert.NotEmpty(entityTypes);
        Assert.All(entityTypes, entity => Assert.Equal("auth", entity.GetSchema()));
        Assert.DoesNotContain(
            entityTypes,
            entity =>
                entity.ClrType.Namespace?.Contains("Inventory", StringComparison.Ordinal) == true ||
                entity.ClrType.Namespace?.Contains("Reservation", StringComparison.Ordinal) == true);
        Assert.Null(context.Model.FindEntityType(typeof(User))?.FindNavigation("Reservations"));
    }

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
