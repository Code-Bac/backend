using CodeBac.Domain.Common;
using CodeBac.Domain.Enums;

namespace CodeBac.Domain.Entities;

public class ContentRevision : BaseEntity
{
    public string EntityType { get; set; } = string.Empty;
    public Guid? EntityId { get; set; }
    public int RevisionNumber { get; set; } = 1;
    public string ContentSnapshot { get; set; } = string.Empty;
    public Guid AuthorId { get; set; }
    public RevisionStatus Status { get; set; } = RevisionStatus.Draft;

    // Navigation
    public User Author { get; set; } = null!;
    public ICollection<ContentReview> Reviews { get; set; } = [];
}
