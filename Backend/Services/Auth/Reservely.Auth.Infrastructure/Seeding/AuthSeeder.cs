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
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        if (dbContext.Database.IsSqlServer())
        {
            await dbContext.Database.ExecuteSqlRawAsync("""
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock @Resource = 'Reservely.Auth.SeedRoles',
                    @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
                IF @result < 0 THROW 50000, 'Unable to acquire Auth role seed lock.', 1;
                """, cancellationToken);
        }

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
        await transaction.CommitAsync(cancellationToken);
    }

    private static IdentityRole CreateRole(string name) => new(name)
    {
        NormalizedName = name.ToUpperInvariant()
    };
}
