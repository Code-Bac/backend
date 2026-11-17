namespace CodeBac.Application.DTOs.Progress;

/// <summary>
/// Overall curriculum progress for <c>GET /api/v1/progress/summary</c>.
/// </summary>
public record ProgressSummaryDto(
    decimal CurriculumCompletionPercentage,
    int CompletedLessons,
    int InProgressLessons,
    int TotalLessons,
    int TotalPoints,
    int CurrentStreak,
    int LongestStreak);
