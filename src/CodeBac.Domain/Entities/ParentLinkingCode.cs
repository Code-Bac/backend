using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class ParentLinkingCode : BaseEntity
{
    public Guid StudentId { get; set; }
    public string Code { get; set; } = string.Empty;
    public bool IsUsed { get; set; }
    public DateTime? UsedAt { get; set; }

    // Navigation
    public User Student { get; set; } = null!;
}
