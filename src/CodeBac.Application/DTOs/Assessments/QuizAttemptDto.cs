namespace CodeBac.Application.DTOs.Assessments;

/// <summary>
/// Resumable view of a quiz attempt, returned by
/// <c>GET /api/v1/quizzes/{id}/attempts/{attemptId}</c>.
/// </summary>
public record QuizAttemptDto(
    Guid AttemptId,
    Guid QuizId,
    int AttemptNumber,
    string Status,
    int MaxScore,
    string? MasteryTier,
    DateTime StartedAt,
    DateTime ExpiresAt,
    int RemainingSeconds,
    IReadOnlyList<QuizQuestionDto> Questions);
