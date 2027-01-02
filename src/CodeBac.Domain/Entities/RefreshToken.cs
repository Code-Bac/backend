using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class RefreshToken : BaseEntity
{
    public Guid UserId { get; set; }
    public Guid FamilyId { get; set; } = Guid.NewGuid();
    public string TokenHash { get; set; } = string.Empty;
    public bool IsRevoked { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime FamilyExpiresAt { get; set; }

    // Navigation
    public User User { get; set; } = null!;
}
