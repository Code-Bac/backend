using CodeBac.Application.DTOs.Gamification;

namespace CodeBac.Application.DTOs.Progress;

/// <summary>Per-unit lesson progress breakdown embedded in <see cref="ProgressOverviewDto"/>.</summary>
public record UnitProgressDto(
    Guid UnitId,
    Guid SubjectId,
    string TitleAr,
    string TitleEn,
    int OrderIndex,
    int TotalLessons,
    int CompletedLessons,
    int InProgressLessons,
    decimal CompletionPercentage);

/// <summary>
/// Canonical student progress summary (<c>GET /api/v1/progress/overview</c> and parent alias):
/// overall completion, per-unit breakdown, points, streak, and earned/next badges.
/// </summary>
public record ProgressOverviewDto(
    decimal OverallCompletionPercentage,
    int CompletedLessons,
    int InProgressLessons,
    int TotalLessons,
    IReadOnlyList<UnitProgressDto> Units,
    int TotalPoints,
    int CurrentStreak,
    int LongestStreak,
    GamificationBadgeDto? CurrentBadge,
    int? NextBadgeThreshold,
    IReadOnlyList<GamificationBadgeDto> EarnedBadges);

