using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Infrastructure.Health;
using Reservely.Infrastructure.Seeders;
using Reservely.Infrastructure.Services;
using Reservely.Infrastructure.Transactions;
using Reservely.Inventory.Infrastructure.Persistence;
using Reservely.Reservation.Domain.Authorization;
using Reservely.Reservation.Infrastructure.Persistence;
using Reserverly.Application.Reservations.Transactions;
using Reserverly.Domain.Interfaces;

namespace Reservely.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    public static void AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("ReservelyDB")
            ?? throw new InvalidOperationException(
                "Connection string 'ReservelyDB' is required.");

        services.AddScoped<DbConnection>(_ => new SqlConnection(connectionString));
        services.AddInventoryPersistence(
            serviceProvider => serviceProvider.GetRequiredService<DbConnection>());
        services.AddReservationPersistence(
            serviceProvider => serviceProvider.GetRequiredService<DbConnection>());

        services.AddScoped<IApplicationSeedingService, ApplicationSeedingService>();
        services.AddScoped<IDatabaseReadinessProbe, EfDatabaseReadinessProbe>();
        services.AddScoped<IFlightAuthorizationService, FlightAuthorizationService>();
        services.AddScoped<IReservationAuthorizationService, ReservationAuthorizationService>();
        services.AddScoped<IBookingTransactionCoordinator, BookingTransactionCoordinator>();
    }
}
