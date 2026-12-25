using CodeBac.Application.DTOs.Progress;

namespace CodeBac.Application.DTOs.Assessments;

/// <summary>
/// Body of <c>POST /api/v1/quizzes/{id}/attempts/{attemptId}/submit</c>.
/// Every allocated question must appear exactly once; unanswered questions are
/// submitted as <c>SelectedOptionId = null</c> and graded as incorrect.
/// </summary>
public record QuizSubmitRequest(IReadOnlyList<QuizSubmittedAnswerDto> Answers);

public record QuizSubmittedAnswerDto(Guid QuestionId, Guid? SelectedOptionId);

/// <summary>
/// Response of <c>POST /api/v1/quizzes/{id}/attempts/{attemptId}/submit</c>:
/// the graded result with per-question diagnostic feedback (checklist BE-11) and counted score policy.
/// </summary>
public record QuizSubmissionResultDto(
    Guid AttemptId,
    int AttemptNumber,
    string Status,
    decimal Score,
    int MaxScore,
    int CorrectCount,
    int PointsAwarded,
    int AttemptsRemaining,
    IReadOnlyList<QuizQuestionFeedbackDto> Feedback,
    decimal CountedScore = 0,
    string ScorePolicy = "Highest",
    IReadOnlyList<WeakTopicDto>? WeakTopics = null);

/// <summary>Detailed diagnostic feedback for one graded question.</summary>
public record QuizQuestionFeedbackDto(
    Guid QuestionId,
    string QuestionText,
    Guid? SelectedOptionId,
    Guid? CorrectOptionId,
    bool IsCorrect,
    int PointsEarned,
    int PointsPossible,
    string? Explanation,
    string? TextbookReference = null);
