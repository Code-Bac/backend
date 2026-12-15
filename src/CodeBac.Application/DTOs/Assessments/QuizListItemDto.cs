namespace CodeBac.Application.DTOs.Assessments;

/// <summary>
/// One item returned by <c>GET /api/v1/quizzes</c>, including the caller's attempt quota
/// and effective score under the quiz's <c>ScorePolicy</c> (<c>Highest</c> or <c>Latest</c>).
/// </summary>
public record QuizListItemDto(
    Guid Id,
    Guid LessonId,
    Guid UnitId,
    string Title,
    int QuestionCount,
    int MaxAttempts,
    int AttemptsUsed,
    int AttemptsRemaining,
    string ScorePolicy,
    decimal? CountedScore,
    decimal? BestScore,
    decimal? LatestScore
);

