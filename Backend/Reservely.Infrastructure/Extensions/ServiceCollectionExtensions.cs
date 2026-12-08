using System.Data.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Auth.Domain.Entities;
using Reservely.Auth.Infrastructure.Persistence;
using Reservely.Infrastructure.Health;
using Reservely.Infrastructure.Seeders;
using Reservely.Infrastructure.Services;
using Reservely.Infrastructure.Transactions;
using Reservely.Inventory.Infrastructure.Persistence;
using Reservely.Reservation.Domain.Authorization;
using Reservely.Reservation.Infrastructure.Persistence;
using Reserverly.Application.Repositories;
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

        services.AddAuthPersistence(connectionString);
        services.AddScoped<DbConnection>(_ => new SqlConnection(connectionString));
        services.AddInventoryPersistence(
            serviceProvider => serviceProvider.GetRequiredService<DbConnection>());
        services.AddReservationPersistence(
            serviceProvider => serviceProvider.GetRequiredService<DbConnection>());

        services.AddIdentityApiEndpoints<User>()
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<AuthDbContext>();

        services.AddScoped<IApplicationSeedingService, ApplicationSeedingService>();
        services.AddScoped<IDatabaseReadinessProbe, EfDatabaseReadinessProbe>();
        services.AddScoped<IFlightAuthorizationService, FlightAuthorizationService>();
        services.AddScoped<IReservationAuthorizationService, ReservationAuthorizationService>();
        services.AddScoped<ITokenServiceRepository, TokenService>();
        services.AddScoped<IBookingTransactionCoordinator, BookingTransactionCoordinator>();
    }
}
