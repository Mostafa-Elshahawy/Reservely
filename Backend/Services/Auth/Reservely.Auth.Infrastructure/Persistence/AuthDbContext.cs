using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Reservely.Auth.Domain.Entities;

namespace Reservely.Auth.Infrastructure.Persistence;

public sealed class AuthDbContext(DbContextOptions<AuthDbContext> options)
    : IdentityDbContext<User>(options)
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<RefreshFamily> RefreshFamilies => Set<RefreshFamily>();
    public DbSet<SessionToken> SessionTokens => Set<SessionToken>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema(AuthPersistence.Schema);
        modelBuilder.Entity<User>().ToTable("AspNetUsers", AuthPersistence.Schema);
        modelBuilder.Entity<IdentityRole>().ToTable("AspNetRoles", AuthPersistence.Schema);
        modelBuilder.Entity<IdentityUserClaim<string>>()
            .ToTable("AspNetUserClaims", AuthPersistence.Schema);
        modelBuilder.Entity<IdentityUserRole<string>>()
            .ToTable("AspNetUserRoles", AuthPersistence.Schema);
        modelBuilder.Entity<IdentityUserLogin<string>>()
            .ToTable("AspNetUserLogins", AuthPersistence.Schema);
        modelBuilder.Entity<IdentityRoleClaim<string>>()
            .ToTable("AspNetRoleClaims", AuthPersistence.Schema);
        modelBuilder.Entity<IdentityUserToken<string>>()
            .ToTable("AspNetUserTokens", AuthPersistence.Schema);
        modelBuilder.Entity<RefreshFamily>(entity =>
        {
            entity.HasOne<User>().WithMany().HasForeignKey(f => f.UserId);
        });
        modelBuilder.Entity<SessionToken>(entity =>
        {
            entity.HasOne<RefreshFamily>().WithMany().HasForeignKey(t => t.FamilyId);
            entity.Property(t => t.Digest).IsUnicode(false).HasMaxLength(64);
            entity.HasIndex(t => t.Digest).IsUnique();
        });
        modelBuilder.Entity<RefreshToken>(entity =>
        {
            entity.ToTable("RefreshTokens", AuthPersistence.Schema);
            entity.HasOne<User>()
                .WithMany(user => user.RefreshTokens)
                .HasForeignKey("UserId")
                .IsRequired();
        });
    }
}
