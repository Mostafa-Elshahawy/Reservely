namespace Reservely.Auth.Domain.Entities;

public sealed class RefreshFamily
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string UserId { get; init; }
    public DateTime ExpiresAt { get; init; }
    public DateTime? RevokedAt { get; set; }
}
