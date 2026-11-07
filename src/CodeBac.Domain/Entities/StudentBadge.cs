namespace CodeBac.Domain.Entities;

public class StudentBadge
{
    public Guid StudentId { get; set; }
    public Guid BadgeId { get; set; }
    public DateTime EarnedAt { get; set; } = DateTime.UtcNow;

    // Navigation
    public User Student { get; set; } = null!;
    public Badge Badge { get; set; } = null!;
}
