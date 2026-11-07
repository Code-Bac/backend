using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class CommunityAnswer : BaseEntity
{
    public Guid PostId { get; set; }
    public Guid UserId { get; set; }
    public string Content { get; set; } = string.Empty;
    public bool IsBestAnswer { get; set; }

    // Navigation
    public CommunityPost Post { get; set; } = null!;
    public User User { get; set; } = null!;
}
