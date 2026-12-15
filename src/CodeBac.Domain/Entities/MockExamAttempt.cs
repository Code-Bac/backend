using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class MockExamAttempt : BaseEntity
{
    public const int GraceMinutes = 1;

    public Guid StudentId { get; set; }
    public Guid ExamId { get; set; }
    public decimal Score { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }

    // Navigation
    public User Student { get; set; } = null!;
    public MockExam Exam { get; set; } = null!;
    public ICollection<MockExamAnswer> Answers { get; set; } = [];

    public DateTime GetExpiresAt(int durationMinutes) =>
        StartedAt.AddMinutes(durationMinutes + GraceMinutes);

    public bool IsExpiredAt(DateTime utcNow, int durationMinutes) =>
        utcNow > GetExpiresAt(durationMinutes);

    public void MarkExpired(DateTime utcNow)
    {
        if (SubmittedAt is not null)
        {
            return;
        }

        SubmittedAt = utcNow;
        Score = 0;
    }
}
