using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class ParentStudentRelationship : BaseEntity
{
    public Guid ParentId { get; set; }
    public Guid StudentId { get; set; }

    // Navigation
    public User Parent { get; set; } = null!;
    public User Student { get; set; } = null!;
}
