using CodeBac.Domain.Common;
using CodeBac.Domain.Enums;

namespace CodeBac.Domain.Entities;

public class QuizAttempt : BaseEntity
{
    public Guid StudentId { get; set; }
    public Guid QuizId { get; set; }
    public decimal Score { get; set; }
    public QuizAttemptStatus Status { get; set; } = QuizAttemptStatus.InProgress;
    public int AttemptNumber { get; set; } = 1;
    public int MaxScore { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }

    // Navigation
    public User Student { get; set; } = null!;
    public Quiz Quiz { get; set; } = null!;
    public ICollection<QuizAnswer> Answers { get; set; } = [];

    public DateTime GetExpiresAt(int durationMinutes, int graceMinutes) =>
        StartedAt.AddMinutes(durationMinutes + graceMinutes);

    public bool IsExpiredAt(DateTime utcNow, int durationMinutes, int graceMinutes) =>
        utcNow > GetExpiresAt(durationMinutes, graceMinutes);

    public void MarkExpired(DateTime utcNow)
    {
        if (Status != QuizAttemptStatus.InProgress || SubmittedAt is not null)
        {
            return;
        }

        Status = QuizAttemptStatus.Expired;
        SubmittedAt = utcNow;
        Score = 0;
    }
}
