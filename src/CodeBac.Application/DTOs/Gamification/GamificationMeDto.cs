namespace CodeBac.Application.DTOs.Gamification;

/// <summary>
/// Student gamification dashboard summary (<c>GET /api/v1/gamification/me</c>).
/// </summary>
public record GamificationMeDto(
    int TotalPoints,
    GamificationBadgeDto? CurrentBadge,
    int? NextBadgeThreshold,
    int CurrentStreak,
    int LongestStreak,
    int? AllTimeRank,
    int? WeeklyRank,
    bool LeaderboardOptIn);

