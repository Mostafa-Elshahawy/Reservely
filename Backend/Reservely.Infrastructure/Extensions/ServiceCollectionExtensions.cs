using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Auth.Domain.Entities;
using Reservely.Inventory.Domain.Repositories;
using Reservely.Reservation.Domain.Authorization;
using Reservely.Reservation.Domain.Repositories;
using Reservely.Infrastructure.ApplicationContext;
using Reservely.Infrastructure.Health;
using Reservely.Infrastructure.Repositories;
using Reservely.Infrastructure.Seeders;
using Reservely.Infrastructure.Services;
using Reserverly.Application.Repositories;
using Reserverly.Domain.Interfaces;


namespace Reservely.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    public static void AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("ReservelyDB");
        services.AddDbContext<ReservelyDBContext>(options =>
            options.UseSqlServer(connectionString));

        services.AddIdentityApiEndpoints<User>()
             .AddRoles<IdentityRole>()
             .AddEntityFrameworkStores<ReservelyDBContext>();

        services.AddScoped<IApplicationSeedingService, ApplicationSeedingService>();
        services.AddScoped<IDatabaseReadinessProbe, EfDatabaseReadinessProbe>();
        services.AddScoped<IFlightRepository, FlightRepository>();
        services.AddScoped<IReservationRepository, ReservationRepository>();
        services.AddScoped<IFlightAuthorizationService, FlightAuthorizationService>();
        services.AddScoped<IReservationAuthorizationService, ReservationAuthorizationService>();
        services.AddScoped<ITokenServiceRepository, TokenService>();
    }
}
