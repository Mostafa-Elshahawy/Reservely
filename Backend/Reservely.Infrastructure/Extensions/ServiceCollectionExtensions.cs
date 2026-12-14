using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Reservely.Infrastructure.Health;
using Reservely.Infrastructure.Seeders;
using Reservely.Infrastructure.Services;
using Reservely.Infrastructure.Transactions;
using Reservely.Reservation.Domain.Authorization;
using Reservely.Reservation.Infrastructure.Persistence;
using System.Net.Http;
using Reservely.Inventory.Infrastructure.Persistence;
using Reserverly.Domain.Interfaces;

namespace Reservely.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    public static void AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration, bool allowDevelopmentHttp)
    {
        var connectionString = configuration.GetConnectionString("ReservelyDB")
            ?? throw new InvalidOperationException(
                "Connection string 'ReservelyDB' is required.");

        services.AddScoped<DbConnection>(_ => new SqlConnection(connectionString));
        services.AddInventoryPersistence(sp => sp.GetRequiredService<DbConnection>());
        services.AddScoped<IFlightAuthorizationService, FlightAuthorizationService>();
        services.AddReservationPersistence(
            serviceProvider => serviceProvider.GetRequiredService<DbConnection>());

        services.AddScoped<IApplicationSeedingService, ApplicationSeedingService>();
        services.AddScoped<IDatabaseReadinessProbe, EfDatabaseReadinessProbe>();
        services.AddScoped<IReservationAuthorizationService, ReservationAuthorizationService>();
        var key = configuration["Inventory:ReservationKey"];
        if (key == null || !Convert.TryFromBase64String(key, new byte[32], out var length) || length != 32)
            throw new InvalidOperationException("Inventory:ReservationKey must be a base64-encoded 32-byte key.");
        if (!Uri.TryCreate(configuration["Inventory:BaseAddress"], UriKind.Absolute, out var address) ||
            address.Scheme is not ("https" or "http") || address.PathAndQuery != "/" ||
            address.Fragment != "" || address.UserInfo != "")
            throw new InvalidOperationException("Inventory:BaseAddress must be an internal HTTP(S) origin.");
        if (!allowDevelopmentHttp && address.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Production Inventory requests require HTTPS.");
        services.AddHttpClient<InventoryClient>("inventory", client =>
        {
            client.BaseAddress = address;
            client.Timeout = TimeSpan.FromSeconds(5);
            client.DefaultRequestHeaders.Add("X-Inventory-Key", key);
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            .RedactLoggedHeaders(["X-Inventory-Key"]);
        services.AddScoped<BookingWorkflow>();
    }
}
