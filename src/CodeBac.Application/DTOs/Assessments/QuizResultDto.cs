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
    int AttemptsRemaining,
    int QuestionsAllocated);
