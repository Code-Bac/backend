using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class AnswerOption : BaseEntity
{
    public Guid QuestionId { get; set; }
    public string OptionText { get; set; } = string.Empty;
    public bool IsCorrect { get; set; }

    // Navigation
    public Question Question { get; set; } = null!;
}
