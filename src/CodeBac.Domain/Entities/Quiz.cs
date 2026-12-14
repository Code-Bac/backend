using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class Quiz : SoftDeletableEntity
{
    public Guid LessonId { get; set; }
    public string Title { get; set; } = string.Empty;
    public int MaxAttempts { get; set; } = 3;
    public string ScorePolicy { get; set; } = "Highest";

    // Navigation
    public Lesson Lesson { get; set; } = null!;
    public ICollection<QuizQuestion> QuizQuestions { get; set; } = [];
    public ICollection<QuizAttempt> Attempts { get; set; } = [];
}
