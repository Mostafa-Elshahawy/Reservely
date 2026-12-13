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
        foreach (var name in new[] { "User", "Admin" })
        {
            var role = CreateRole(name);
            if (!await dbContext.Roles.AnyAsync(
                    existing => existing.NormalizedName == role.NormalizedName, cancellationToken))
            {
                dbContext.Roles.Add(role);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static IdentityRole CreateRole(string name) => new(name)
    {
        NormalizedName = name.ToUpperInvariant()
    };
}
