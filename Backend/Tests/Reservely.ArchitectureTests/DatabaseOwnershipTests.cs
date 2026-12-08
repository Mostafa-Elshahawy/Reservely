using Microsoft.EntityFrameworkCore;
using Reservely.Auth.Domain.Entities;
using Reservely.Auth.Infrastructure.Persistence;
using Reservely.ArchitectureTests.Infrastructure;
using Reservely.Inventory.Domain.Entities;
using Reservely.Inventory.Infrastructure.Persistence;

namespace Reservely.ArchitectureTests;

public sealed class DatabaseOwnershipTests
{
    [Fact]
    public void InventoryContextOwnsOnlyInventorySchema()
    {
        var options = new DbContextOptionsBuilder<InventoryDbContext>()
            .UseSqlServer(
                "Server=localhost;Database=ReservelyArchitecture;Trusted_Connection=True")
            .Options;

        using var context = new InventoryDbContext(options);
        var entityTypes = context.Model.GetEntityTypes().ToArray();

        Assert.Equal(3, entityTypes.Length);
        Assert.All(entityTypes, entity => Assert.Equal("inventory", entity.GetSchema()));
        Assert.Contains(entityTypes, entity => entity.ClrType == typeof(Airport));
        Assert.Contains(entityTypes, entity => entity.ClrType == typeof(Flight));
        Assert.Contains(entityTypes, entity => entity.ClrType == typeof(FlightClass));
        Assert.DoesNotContain(
            entityTypes,
            entity =>
                entity.ClrType.Namespace?.Contains("Auth", StringComparison.Ordinal) == true ||
                entity.ClrType.Namespace?.Contains("Reservation", StringComparison.Ordinal) == true);

        var flight = context.Model.FindEntityType(typeof(Flight));
        Assert.Contains(
            flight!.GetForeignKeys(),
            foreignKey =>
                foreignKey.PrincipalEntityType.ClrType == typeof(Airport) &&
                foreignKey.Properties.Single().Name == nameof(Flight.DepartureAirportId));
        Assert.Contains(
            flight.GetForeignKeys(),
            foreignKey =>
                foreignKey.PrincipalEntityType.ClrType == typeof(Airport) &&
                foreignKey.Properties.Single().Name == nameof(Flight.ArrivalAirportId));

        var flightClass = context.Model.FindEntityType(typeof(FlightClass));
        Assert.Contains(
            flightClass!.GetForeignKeys(),
            foreignKey =>
                foreignKey.PrincipalEntityType.ClrType == typeof(Flight) &&
                foreignKey.Properties.Single().Name == nameof(FlightClass.FlightId));
    }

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
