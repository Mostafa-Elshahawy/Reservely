using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Auth.Infrastructure.Seeding;

namespace Reservely.Auth.Infrastructure.Persistence;

public static class AuthPersistence
{
    public const string Schema = "auth";
    public const string MigrationsHistoryTable = "__EFMigrationsHistory";

    public static IServiceCollection AddAuthPersistence(
        this IServiceCollection services,
        string connectionString)
    {
        services.AddDbContext<AuthDbContext>(options =>
            options.UseSqlServer(
                connectionString,
                sql => sql.MigrationsHistoryTable(MigrationsHistoryTable, Schema)));
        services.AddScoped<IAuthSeeder, AuthSeeder>();

        return services;
    }
}
