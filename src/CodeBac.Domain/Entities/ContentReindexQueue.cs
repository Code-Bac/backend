using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class ContentReindexQueue : BaseEntity
{
    public string EntityType { get; set; } = string.Empty;
    public Guid EntityId { get; set; }
    public Guid RevisionId { get; set; }
    public string Status { get; set; } = "Pending";
    public DateTime? ProcessedAt { get; set; }
    public string? ErrorMessage { get; set; }

    // Navigation
    public ContentRevision? Revision { get; set; }
}

