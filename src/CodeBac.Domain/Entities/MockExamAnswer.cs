using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class MockExamAnswer : BaseEntity
{
    public Guid AttemptId { get; set; }
    public Guid QuestionId { get; set; }
    public Guid? SelectedOptionId { get; set; }
    public bool IsCorrect { get; set; }

    // Navigation
    public MockExamAttempt Attempt { get; set; } = null!;
    public Question Question { get; set; } = null!;
    public AnswerOption? SelectedOption { get; set; }
}
