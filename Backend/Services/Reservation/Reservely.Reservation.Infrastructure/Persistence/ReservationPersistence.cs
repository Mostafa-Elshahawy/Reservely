using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Reservely.Reservation.Infrastructure.Persistence;

public static class ReservationPersistence
{
    public const string Schema = "reservation";
    public const string MigrationsHistoryTable = "__EFMigrationsHistory";

    public static IServiceCollection AddReservationPersistence(
        this IServiceCollection services,
        Func<IServiceProvider, DbConnection> connectionFactory)
    {
        services.AddDbContext<ReservationDbContext>((serviceProvider, options) =>
            options.UseSqlServer(
                connectionFactory(serviceProvider),
                contextOwnsConnection: false,
                sqlServerOptionsAction: sql =>
                    sql.MigrationsHistoryTable(MigrationsHistoryTable, Schema)));

        return services;
    }
}
