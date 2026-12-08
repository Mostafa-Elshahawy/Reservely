using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Reservely.Auth.Infrastructure.Persistence;

namespace Reservely.Auth.Infrastructure.Seeding;

public interface IAuthSeeder
{
    Task SeedAsync(CancellationToken cancellationToken = default);
}

internal sealed class AuthSeeder(AuthDbContext dbContext) : IAuthSeeder
{
    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        if (await dbContext.Roles.AnyAsync(cancellationToken))
        {
            return;
        }

        dbContext.Roles.AddRange(
            CreateRole("User"),
            CreateRole("Admin"));
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static IdentityRole CreateRole(string name) => new(name)
    {
        NormalizedName = name.ToUpperInvariant()
    };
}
