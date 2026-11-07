using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class StudentProfile : BaseEntity
{
    public Guid StudentId { get; set; }
    public int TotalPoints { get; set; }
    public bool LeaderboardOptIn { get; set; } = true;

    // Navigation
    public User Student { get; set; } = null!;
}
