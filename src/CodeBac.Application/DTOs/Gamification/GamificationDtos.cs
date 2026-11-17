namespace CodeBac.Application.DTOs.Gamification;

/// <summary>One row of the student's points ledger (<c>GET /api/v1/gamification/points</c>).</summary>
public record PointTransactionDto(
    Guid Id,
    int Points,
    string Reason,
    DateTime CreatedAt);

/// <summary>
/// A milestone badge, with <see cref="EarnedAt"/> set only when the student has earned it.
/// </summary>
public record GamificationBadgeDto(
    Guid BadgeId,
    string Title,
    string Description,
    string Level,
    int PointsThreshold,
    DateTime? EarnedAt);

/// <summary>
/// Earned and still-locked milestone badges (<c>GET /api/v1/gamification/badges</c>).
/// <see cref="NextThreshold"/> is the cheapest locked badge, or null when all are earned.
/// </summary>
public record BadgeProgressDto(
    IReadOnlyList<GamificationBadgeDto> Earned,
    IReadOnlyList<GamificationBadgeDto> Locked,
    int TotalPoints,
    int? NextThreshold);
