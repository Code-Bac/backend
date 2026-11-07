using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class Streak : BaseEntity
{
    public Guid StudentId { get; set; }
    public int CurrentStreak { get; set; }
    public int LongestStreak { get; set; }
    public DateOnly LastLoginDate { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    // Navigation
    public User Student { get; set; } = null!;
}
