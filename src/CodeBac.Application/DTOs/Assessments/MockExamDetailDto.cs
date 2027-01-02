namespace CodeBac.Application.DTOs.Assessments;

/// <summary>
/// Response of <c>GET /api/v1/mock-exams/{id}</c>: exam metadata and the caller's quota.
/// Questions and options are intentionally withheld until a timed attempt is started
/// (served exclusively via <c>GET /api/v1/mock-exams/{id}/attempts/{attemptId}</c>).
/// </summary>
public record MockExamDetailDto(
    Guid ExamId,
    Guid SubjectId,
    string SubjectTitleEn,
    string Title,
    int DurationMinutes,
    int MaxAttempts,
    string ScorePolicy,
    int QuestionCount,
    int AttemptsUsed,
    int AttemptsRemaining,
    decimal? BestScore);
