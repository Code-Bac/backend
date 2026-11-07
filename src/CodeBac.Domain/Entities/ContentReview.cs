using CodeBac.Domain.Common;
using CodeBac.Domain.Enums;

namespace CodeBac.Domain.Entities;

public class ContentReview : BaseEntity
{
    public Guid RevisionId { get; set; }
    public Guid ReviewerId { get; set; }
    public ReviewDecision Decision { get; set; }
    public string? Comments { get; set; }
    public DateTime ReviewedAt { get; set; } = DateTime.UtcNow;

    // Navigation
    public ContentRevision Revision { get; set; } = null!;
    public User Reviewer { get; set; } = null!;
}
