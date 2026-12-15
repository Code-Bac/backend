namespace CodeBac.Application.DTOs.Assessments;

/// <summary>
/// Response of <c>GET /api/v1/mock-exams/{id}</c>: exam metadata, caller's quota,
/// and active questions in stable order with zero answer keys or explanations.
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
    decimal? BestScore,
    IReadOnlyList<MockExamQuestionDto> Questions);

