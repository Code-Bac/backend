using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class MockExam : BaseEntity, ISoftDeletable
{
    public Guid SubjectId { get; set; }
    public string Title { get; set; } = string.Empty;
    public int DurationMinutes { get; set; }
    public int MaxAttempts { get; set; } = 3;
    public string ScorePolicy { get; set; } = "Highest";
    public bool IsDeleted { get; set; }

    // Navigation
    public Subject Subject { get; set; } = null!;
    public ICollection<MockExamQuestion> Questions { get; set; } = [];
    public ICollection<MockExamAttempt> Attempts { get; set; } = [];
}
