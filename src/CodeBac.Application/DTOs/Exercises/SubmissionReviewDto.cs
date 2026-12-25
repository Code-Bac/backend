using CodeBac.Application.DTOs.Ai;

namespace CodeBac.Application.DTOs.Exercises;

/// <summary>
/// Response of <c>GET /api/v1/exercises/{id}/submissions/{submissionId}/review</c>.
/// <c>Status</c> is one of <c>"pending"</c>, <c>"available"</c>, or <c>"unavailable"</c>.
/// </summary>
public record SubmissionReviewDto(
    Guid SubmissionId,
    Guid ExerciseId,
    string Status,
    string? Feedback,
    bool? LooksCorrect = null,
    IReadOnlyList<CodeReviewSuggestionDto>? Suggestions = null,
    string? SyntaxError = null
);

