namespace Reservely.Auth.Domain.Entities;

public sealed class SessionToken
{
    public long Id { get; init; }
    public required string Digest { get; init; }
    public Guid FamilyId { get; init; }
    public DateTime? ConsumedAt { get; set; }
}
