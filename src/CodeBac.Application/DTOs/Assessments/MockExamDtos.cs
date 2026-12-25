namespace CodeBac.Application.DTOs.Assessments;

/// <summary>Summary row of <c>GET /api/v1/mock-exams</c>.</summary>
public record MockExamSummaryDto(
    Guid ExamId,
    Guid SubjectId,
    string SubjectTitleEn,
    string Title,
    int DurationMinutes,
    int MaxAttempts,
    int QuestionCount,
    int AttemptsUsed,
    int AttemptsRemaining,
    decimal? BestScore);

/// <summary>Response of <c>POST /api/v1/mock-exams/{id}/start</c>.</summary>
public record MockExamStartDto(
    Guid AttemptId,
    DateTime StartedAt,
    int DurationMinutes,
    DateTime ExpiresAt,
    int QuestionCount,
    int AttemptsUsed,
    int AttemptsRemaining);

/// <summary>
/// Body of <c>POST /api/v1/mock-exams/{id}/attempts/{attemptId}/submit</c>.
/// Every exam question must appear exactly once; unanswered questions are graded
/// as incorrect.
/// </summary>
public record MockExamSubmitRequest(IReadOnlyList<MockExamSubmittedAnswerDto> Answers);

public record MockExamSubmittedAnswerDto(Guid QuestionId, Guid? SelectedOptionId);

/// <summary>Response of the mock exam submit endpoint.</summary>
public record MockExamResultDto(
    Guid AttemptId,
    string Status,
    decimal Score,
    int CorrectCount,
    int TotalQuestions,
    decimal Percentage,
    int PointsAwarded,
    /// <summary>Score that counts under the exam's Highest/Latest policy.</summary>
    decimal FinalScore,
    int AttemptsRemaining);

/// <summary>One question of a resumable mock exam attempt (no correctness leaked).</summary>
public record MockExamQuestionDto(
    Guid QuestionId,
    string QuestionText,
    int Order,
    IReadOnlyList<AnswerOptionDto> Options,
    string? Difficulty = null,
    string? TextbookReference = null);

/// <summary>Resumable view of a mock exam attempt, returned by the attempt read endpoint.</summary>
public record MockExamAttemptDto(
    Guid AttemptId,
    Guid ExamId,
    DateTime StartedAt,
    DateTime ExpiresAt,
    int RemainingSeconds,
    int QuestionCount,
    IReadOnlyList<MockExamQuestionDto> Questions);
