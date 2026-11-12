namespace CodeBac.Application.DTOs.Assessments;

/// <summary>
/// Response of <c>POST /api/v1/quizzes/{id}/start</c>.
/// </summary>
public record QuizResultDto(
    Guid AttemptId,
    int AttemptNumber,
    DateTime StartedAt,
    int DurationMinutes,
    int MaxScore,
    string MasteryTier,
    int AttemptsRemaining,
    int QuestionsAllocated);
