using CodeBac.Infrastructure.Persistence;
using CodeBac.Infrastructure.Services;

namespace CodeBac.WebApi.Support;

/// <summary>
/// Milestone badge engine (Task BE-16): delegates to <see cref="PointsService.AwardMilestoneBadgesAsync"/>
/// so badge awarding logic lives in one shared Infrastructure helper.
/// </summary>
public static class MilestoneBadgeService
{
    /// <summary>Classic milestone thresholds mirrored by <c>CurriculumSeeder</c> and the SRS (points → level).</summary>
    public static readonly (int Threshold, string Title, string Level)[] Milestones =
    [
        (100, "Bronze Achiever", "Bronze"),
        (500, "Silver Striver", "Silver"),
        (1500, "Gold Performer", "Gold"),
        (3000, "Platinum Master", "Platinum")
    ];

    /// <summary>
    /// Awards all newly-earned milestone badges for the student's current total points.
    /// Call after any points award, inside the caller's transaction if one is open.
    /// </summary>
    public static Task<int> AwardMilestoneBadgesAsync(
        CodeBacDbContext db, Guid studentId, DateTime now, CancellationToken ct = default) =>
        PointsService.AwardMilestoneBadgesAsync(db, studentId, now, ct);
}
