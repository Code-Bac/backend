namespace CodeBac.Application.DTOs.Progress;

/// <summary>
/// Badge summary embedded in the student dashboard.
/// </summary>
public record BadgeDto(Guid BadgeId, string Title, string Level, DateTime EarnedAt);

/// <summary>
/// Unified student analytics payload for <c>GET /api/v1/users/me/dashboard</c> (Task BE-14).
/// </summary>
public record StudentDashboardDto(
    int TotalPoints,
    int CurrentStreak,
    int LongestStreak,
    BadgeDto? CurrentBadge,
    decimal CurriculumCompletionPercentage,
    int CompletedLessons,
    int TotalLessons,
    IReadOnlyList<WeakTopicDto> WeakTopics);
