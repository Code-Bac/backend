using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class Question : BaseEntity, ISoftDeletable
{
    public Guid LessonId { get; set; }
    public string QuestionText { get; set; } = string.Empty;
    public string QuestionType { get; set; } = string.Empty;
    public string Difficulty { get; set; } = string.Empty;
    public string? Explanation { get; set; }
    public string? TextbookReference { get; set; }
    public bool IsDeleted { get; set; }

    // Navigation
    public Lesson Lesson { get; set; } = null!;
    public ICollection<AnswerOption> Options { get; set; } = [];
    public ICollection<QuizQuestion> QuizQuestions { get; set; } = [];
    public ICollection<MockExamQuestion> MockExamQuestions { get; set; } = [];
}
