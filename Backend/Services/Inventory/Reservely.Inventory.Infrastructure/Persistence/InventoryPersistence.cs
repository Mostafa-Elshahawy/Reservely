using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Inventory.Domain.Repositories;
using Reservely.Inventory.Infrastructure.Repositories;
using Reservely.Inventory.Infrastructure.Seeding;

namespace Reservely.Inventory.Infrastructure.Persistence;

public static class InventoryPersistence
{
    public const string Schema = "inventory";
    public const string MigrationsHistoryTable = "__EFMigrationsHistory";

    public static IServiceCollection AddInventoryPersistence(
        this IServiceCollection services,
        Func<IServiceProvider, DbConnection> connectionFactory)
    {
        services.AddDbContext<InventoryDbContext>((serviceProvider, options) =>
            options.UseSqlServer(
                connectionFactory(serviceProvider),
                contextOwnsConnection: false,
                sqlServerOptionsAction: sql =>
                    sql.MigrationsHistoryTable(MigrationsHistoryTable, Schema)));
        services.AddScoped<IInventorySeeder, InventorySeeder>();
        services.AddScoped<IFlightRepository, FlightRepository>();

        return services;
    }
}
