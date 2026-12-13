using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Reservely.Auth.Domain.Entities;
using Reservely.Auth.Infrastructure.Persistence;

namespace Reservely.Auth.Api.Security;

internal sealed record UserInfo(string Id, string FirstName, string LastName, string FullName,
    string? Email, IReadOnlyCollection<string> Roles)
{
    public static UserInfo From(User user, string[] roles) =>
        new(user.Id, user.FirstName, user.LastName, user.FullName, user.Email, roles);
}

internal sealed record SessionResult(UserInfo User, string Token, string RawRefresh, DateTime ExpiresAt);

internal sealed class RefreshSessions(AuthDbContext db, UserManager<User> users, AccessTokenIssuer issuer, TimeProvider clock)
{
    // The caller owns the registration or login transaction.
    public async Task<SessionResult?> StartAsync(User user, CancellationToken ct)
    {
        var roles = (await users.GetRolesAsync(user)).ToArray();
        if (!AccessTokenIssuer.CanIssue(user, roles)) return null;
        var family = new RefreshFamily { UserId = user.Id, ExpiresAt = clock.GetUtcNow().UtcDateTime.AddDays(10) };
        db.RefreshFamilies.Add(family);
        return await IssueAsync(user, roles, family, ct);
    }

    public async Task<SessionResult?> RotateAsync(string rawToken, CancellationToken ct)
    {
        var digest = Digest(rawToken);
        var family = await db.RefreshFamilies.AsNoTracking()
            .SingleOrDefaultAsync(f => db.SessionTokens.Any(t => t.FamilyId == f.Id && t.Digest == digest), ct);
        if (family == null) return null;

        // Read roles before taking the family lock. A concurrent role change revokes
        // this family in its transaction, so it cannot leave a usable successor.
        var user = await users.FindByIdAsync(family.UserId);
        if (user == null) return null;
        var roles = (await users.GetRolesAsync(user)).ToArray();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        // Acquire the same write lock as logout and role revocation before testing consumption.
        var locked = await db.RefreshFamilies
            .Where(f => f.Id == family.Id && f.RevokedAt == null && f.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.RevokedAt, (DateTime?)null), ct);
        if (locked == 0 || family.ExpiresAt <= clock.GetUtcNow().UtcDateTime) return null;

        var consumed = await db.SessionTokens
            .Where(t => t.FamilyId == family.Id && t.Digest == digest && t.ConsumedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ConsumedAt, now), ct);
        if (consumed != 1 || !AccessTokenIssuer.CanIssue(user, roles))
        {
            await RevokeFamiliesAsync(db.RefreshFamilies.Where(f => f.Id == family.Id), ct);
            await transaction.CommitAsync(ct);
            return null;
        }

        var result = await IssueAsync(user, roles, family, ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task RevokeAsync(string rawToken, CancellationToken ct)
    {
        var digest = Digest(rawToken);
        var familyId = await db.SessionTokens.Where(t => t.Digest == digest)
            .Select(t => (Guid?)t.FamilyId).SingleOrDefaultAsync(ct);
        if (familyId != null)
            await RevokeFamiliesAsync(db.RefreshFamilies.Where(f => f.Id == familyId), ct);
    }

    public Task RevokeAllAsync(string userId, CancellationToken ct) =>
        RevokeFamiliesAsync(db.RefreshFamilies.Where(f => f.UserId == userId), ct);

    private Task RevokeFamiliesAsync(IQueryable<RefreshFamily> families, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return families.Where(f => f.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(f => f.RevokedAt, now), ct);
    }

    private async Task<SessionResult> IssueAsync(User user, string[] roles, RefreshFamily family, CancellationToken ct)
    {
        var raw = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        db.SessionTokens.Add(new SessionToken { Digest = Digest(raw), FamilyId = family.Id });
        await db.SaveChangesAsync(ct);
        return new(UserInfo.From(user, roles), issuer.Issue(user, roles), raw, family.ExpiresAt);
    }

    private static string Digest(string raw) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
}
