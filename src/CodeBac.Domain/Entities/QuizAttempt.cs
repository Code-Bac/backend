using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class QuizAttempt : BaseEntity
{
    public Guid StudentId { get; set; }
    public Guid QuizId { get; set; }
    public decimal Score { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }

    // Navigation
    public User Student { get; set; } = null!;
    public Quiz Quiz { get; set; } = null!;
    public ICollection<QuizAnswer> Answers { get; set; } = [];
}
