using Microsoft.AspNetCore.Authentication.JwtBearer;
using Reservely.Security;
using Microsoft.OpenApi;
using Reservely.API.Middlewares;
using Serilog;

namespace Reservely.API.Extensions;
public static class ServiceCollectionExtensions
{
    public static void AddPresentation(this WebApplicationBuilder builder)
    {
        builder.Services.AddControllers();

        builder.Services.AddLocalJwt(builder.Configuration);
        builder.Services.AddAuthorization(options =>
            options.AddPolicy("InventoryWrite", policy => policy
                .RequireRole("Admin")
                .RequireClaim("scope", "inventory.write")));

        builder.Services.AddEndpointsApiExplorer();

        builder.Services.AddScoped<ErrorHandlingMiddleware>();

        builder.Host.UseSerilog((context, configuration) =>
        configuration.ReadFrom.Configuration(context.Configuration)
        );

        builder.Services.AddSwaggerGen(s =>
        {
            s.SwaggerDoc("v1", new OpenApiInfo { 
                Title = "Reservely API",
                Version = "v1" 
            });

            var securityScheme = new OpenApiSecurityScheme
            {
                Name = "Authorization",
                Description = "Enter 'Bearer {your token}'",
                In = ParameterLocation.Header,
                Type = SecuritySchemeType.ApiKey,
                Scheme = "Bearer",
                BearerFormat = "JWT"
            };

            s.AddSecurityDefinition(JwtBearerDefaults.AuthenticationScheme, securityScheme);

            s.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                {
                    new OpenApiSecuritySchemeReference(
                        JwtBearerDefaults.AuthenticationScheme,
                        document),
                    []
                }
            });

        });
    }
}
