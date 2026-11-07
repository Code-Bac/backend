using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class QuizAnswer : BaseEntity
{
    public Guid AttemptId { get; set; }
    public Guid QuestionId { get; set; }
    public Guid? SelectedOptionId { get; set; }
    public bool IsCorrect { get; set; }

    // Navigation
    public QuizAttempt Attempt { get; set; } = null!;
    public Question Question { get; set; } = null!;
    public AnswerOption? SelectedOption { get; set; }
}
