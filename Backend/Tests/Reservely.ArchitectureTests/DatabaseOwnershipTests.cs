using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Reservely.Auth.Domain.Entities;
using Reservely.Auth.Infrastructure.Persistence;
using Reservely.ArchitectureTests.Infrastructure;
using Reservely.Inventory.Domain.Entities;
using Reservely.Inventory.Infrastructure.Persistence;
using Reservely.Reservation.Infrastructure.Persistence;
using ReservationEntity = Reservely.Reservation.Domain.Entities.Reservation;

namespace Reservely.ArchitectureTests;

public sealed class DatabaseOwnershipTests
{
    [Fact]
    public void LegacyContextAndMigrationChainAreRemoved()
    {
        Assert.False(File.Exists(Path.Combine(
            RepositoryPaths.Backend,
            "Reservely.Infrastructure",
            "ApplicationContext",
            "ReservelyDBContext.cs")));
        var legacyMigrations = Path.Combine(
            RepositoryPaths.Backend,
            "Reservely.Infrastructure",
            "Migrations");
        Assert.Empty(Directory.Exists(legacyMigrations)
            ? Directory.EnumerateFiles(legacyMigrations)
            : []);
        Assert.False(File.Exists(Path.Combine(
            RepositoryPaths.Backend,
            "Reservely.Infrastructure",
            "Repositories",
            "FlightRepository.cs")));
        Assert.False(File.Exists(Path.Combine(
            RepositoryPaths.Backend,
            "Reservely.Infrastructure",
            "Repositories",
            "ReservationRepository.cs")));
    }

    [Fact]
    public void OwnersHaveInitialMigrationsAndSnapshots()
    {
        var owners = new[]
        {
            new OwnerMigration(
                "Auth",
                "auth",
                "InitialAuth",
                typeof(AuthDbContext),
                AuthPersistence.MigrationsHistoryTable),
            new OwnerMigration(
                "Inventory",
                "inventory",
                "InitialInventory",
                typeof(InventoryDbContext),
                InventoryPersistence.MigrationsHistoryTable),
            new OwnerMigration(
                "Reservation",
                "reservation",
                "InitialReservation",
                typeof(ReservationDbContext),
                ReservationPersistence.MigrationsHistoryTable)
        };

        foreach (var owner in owners)
        {
            var assemblyTypes = owner.ContextType.Assembly.GetTypes();
            Assert.Contains(
                assemblyTypes,
                type =>
                    typeof(Migration).IsAssignableFrom(type) &&
                    type.Name.Contains(owner.InitialMigration, StringComparison.Ordinal));
            Assert.Single(
                assemblyTypes,
                type => typeof(ModelSnapshot).IsAssignableFrom(type));
            Assert.Equal("__EFMigrationsHistory", owner.HistoryTable);

            var migrationsDirectory = Path.Combine(
                RepositoryPaths.Backend,
                "Services",
                owner.Name,
                $"Reservely.{owner.Name}.Infrastructure",
                "Migrations");
            var migrationFile = Directory
                .EnumerateFiles(migrationsDirectory, $"*_{owner.InitialMigration}.cs")
                .Single(path => !path.EndsWith(".Designer.cs", StringComparison.Ordinal));
            var snapshotFile = Directory
                .EnumerateFiles(migrationsDirectory, "*ModelSnapshot.cs")
                .Single();
            Assert.Contains(
                $"name: \"{owner.Schema}\"",
                File.ReadAllText(migrationFile),
                StringComparison.Ordinal);
            Assert.Contains(
                $"HasDefaultSchema(\"{owner.Schema}\")",
                File.ReadAllText(snapshotFile),
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ReservationMigrationHasNoCrossOwnerForeignKeys()
    {
        var migrationsDirectory = Path.Combine(
            RepositoryPaths.Backend,
            "Services",
            "Reservation",
            "Reservely.Reservation.Infrastructure",
            "Migrations");
        var migrationFile = Directory
            .EnumerateFiles(migrationsDirectory, "*_InitialReservation.cs")
            .Single(path => !path.EndsWith(".Designer.cs", StringComparison.Ordinal));
        var migration = File.ReadAllText(migrationFile);

        Assert.DoesNotContain("ForeignKey", migration, StringComparison.Ordinal);
        Assert.DoesNotContain("auth", migration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("inventory", migration, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReservationContextOwnsOnlyReservationSchema()
    {
        var options = new DbContextOptionsBuilder<ReservationDbContext>()
            .UseSqlServer(
                "Server=localhost;Database=ReservelyArchitecture;Trusted_Connection=True")
            .Options;

        using var context = new ReservationDbContext(options);
        var entityTypes = context.Model.GetEntityTypes().ToArray();

        Assert.Equal(4, entityTypes.Length);
        Assert.All(entityTypes, entity => Assert.Equal("reservation", entity.GetSchema()));
        Assert.Contains(entityTypes, entity => entity.ClrType == typeof(Reservely.Reservation.Domain.Entities.BookingOperation));
        var reservation = Assert.Single(entityTypes, entity => entity.ClrType == typeof(ReservationEntity));
        Assert.Equal(typeof(ReservationEntity), reservation.ClrType);
        Assert.Equal("reservation", reservation.GetSchema());
    }

    [Fact]
    public void ReservationHasNoCrossOwnerRelationship()
    {
        var options = new DbContextOptionsBuilder<ReservationDbContext>()
            .UseSqlServer(
                "Server=localhost;Database=ReservelyArchitecture;Trusted_Connection=True")
            .Options;

        using var context = new ReservationDbContext(options);
        var reservation = context.Model.FindEntityType(typeof(ReservationEntity));

        Assert.NotNull(reservation);
        Assert.Empty(reservation.GetForeignKeys());
        Assert.Empty(reservation.GetNavigations());

        var propertyNames = reservation.GetProperties()
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);
        var snapshotProperties = new[]
        {
            nameof(ReservationEntity.UserId),
            nameof(ReservationEntity.FlightId),
            nameof(ReservationEntity.CabinClassCode),
            nameof(ReservationEntity.PricePerSeat),
            nameof(ReservationEntity.Airline),
            nameof(ReservationEntity.FlightNumber),
            nameof(ReservationEntity.FlightStatusCode),
            nameof(ReservationEntity.DepartureLounge),
            nameof(ReservationEntity.ArrivalLounge),
            nameof(ReservationEntity.DepartureTime),
            nameof(ReservationEntity.ArrivalTime),
            nameof(ReservationEntity.DepartureAirportName),
            nameof(ReservationEntity.ArrivalAirportName),
            nameof(ReservationEntity.DepartureCity),
            nameof(ReservationEntity.DepartureCountry),
            nameof(ReservationEntity.ArrivalCity),
            nameof(ReservationEntity.ArrivalCountry)
        };

        Assert.All(snapshotProperties, property => Assert.Contains(property, propertyNames));
        Assert.Null(reservation.FindProperty("Duration"));

        var userId = reservation.FindProperty(nameof(ReservationEntity.UserId));
        Assert.NotNull(userId);
        Assert.Equal(450, userId.GetMaxLength());
        Assert.Contains(
            reservation.GetIndexes(),
            index => index.Properties.Select(property => property.Name)
                .SequenceEqual([nameof(ReservationEntity.UserId)]));
        Assert.Contains(
            reservation.GetIndexes(),
            index => index.Properties.Select(property => property.Name)
                .SequenceEqual([nameof(ReservationEntity.FlightId)]));
    }

    [Theory]
    [InlineData("Auth")]
    [InlineData("Inventory")]
    [InlineData("Reservation")]
    public void OwnerDesignTimeFactoryRequiresExplicitConnectionString(string owner)
    {
        var factory = Path.Combine(
            RepositoryPaths.Backend,
            "Services",
            owner,
            $"Reservely.{owner}.Infrastructure",
            "Persistence",
            $"{owner}DbContextFactory.cs");
        var source = File.ReadAllText(factory);

        Assert.Contains(
            "RESERVELY_DESIGN_TIME_CONNECTION_STRING",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain("ReservelyDesignTime", source, StringComparison.Ordinal);
    }

    [Fact]
    public void InventoryContextOwnsOnlyInventorySchema()
    {
        var options = new DbContextOptionsBuilder<InventoryDbContext>()
            .UseSqlServer(
                "Server=localhost;Database=ReservelyArchitecture;Trusted_Connection=True")
            .Options;

        using var context = new InventoryDbContext(options);
        var entityTypes = context.Model.GetEntityTypes().ToArray();

        Assert.Equal(6, entityTypes.Length);
        Assert.Contains(entityTypes, entity => entity.ClrType == typeof(SeatHold));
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
        Assert.DoesNotContain(entityTypes, entity => entity.GetTableName() == "RefreshTokens");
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

    private sealed record OwnerMigration(
        string Name,
        string Schema,
        string InitialMigration,
        Type ContextType,
        string HistoryTable);

    [Fact]
    public void Stage4StorageContract()
    {
        using var db = new ReservationDbContext(new DbContextOptionsBuilder<ReservationDbContext>()
            .UseSqlServer("Server=unused;Database=ModelOnly;Integrated Security=true").Options);
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal("__EFMigrationsHistory", ReservationPersistence.MigrationsHistoryTable);
        Assert.Contains("20261213151712_DurableBookings", db.Database.GetMigrations());
        Assert.EndsWith("_ReliableMessaging", db.Database.GetMigrations().Last());
        var operation = db.Model.FindEntityType(typeof(Reservely.Reservation.Domain.Entities.BookingOperation))!;
        var booking = db.Model.FindEntityType(typeof(ReservationEntity))!;
        Assert.True(operation.FindProperty("Version")!.IsConcurrencyToken);
        Assert.True(booking.FindProperty("ReservationStatus")!.IsConcurrencyToken);
        Assert.Contains(operation.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(["UserId", "Key"]));
        Assert.Contains(booking.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(["BookingId"]));
        Assert.Equal(["PendingHold", "PendingConfirm", "Releasing", "Cancelling", "Completed", "Rejected"],
            Enum.GetNames<Reservely.Reservation.Domain.Entities.BookingPhase>());
        Assert.Equal(["Pending", "Confirmed", "Cancelled", "CancellationPending"],
            Enum.GetNames<Reservely.Reservation.Domain.Entities.ReservationStatus>());
    }
}
