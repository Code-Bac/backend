using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class PointsTransaction : BaseEntity
{
    public Guid StudentId { get; set; }
    public int Points { get; set; }
    public string Reason { get; set; } = string.Empty;

    // Navigation
    public User Student { get; set; } = null!;
}
