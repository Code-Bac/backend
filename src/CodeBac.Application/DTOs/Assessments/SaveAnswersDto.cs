namespace CodeBac.Application.DTOs.Assessments;

/// <summary>
/// Body of <c>PUT /api/v1/quizzes/{id}/attempts/{attemptId}/answers</c>.
/// Partial or full answer updates for an in-progress quiz attempt.
/// </summary>
public record SaveAnswersRequest(IReadOnlyList<QuizSubmittedAnswerDto> Answers);

/// <summary>
/// Response of <c>PUT /api/v1/quizzes/{id}/attempts/{attemptId}/answers</c>.
/// </summary>
public record SaveAnswersResponseDto(
    Guid AttemptId,
    int SavedCount,
    int AnsweredCount,
    int TotalQuestions,
    DateTime SavedAt
);

