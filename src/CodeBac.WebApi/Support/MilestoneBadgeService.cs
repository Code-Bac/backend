using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Support;

/// <summary>
/// Milestone badge engine (Task BE-16): after any points award, awards every badge whose
/// <c>PointsThreshold</c> the student has now reached. Badge definitions live in the
/// <c>BADGES</c> table (seed content); inserts are idempotent via the composite primary
/// key <c>STUDENT_BADGES (student_id, badge_id)</c>, so concurrent or retried awards are safe.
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
    public static async Task<int> AwardMilestoneBadgesAsync(
        CodeBacDbContext db, Guid studentId, DateTime now, CancellationToken ct = default)
    {
        return await db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO ""STUDENT_BADGES"" (student_id, badge_id, earned_at)
            SELECT {studentId}, b.badge_id, {now}
            FROM ""BADGES"" b
            JOIN ""STUDENT_PROFILES"" sp ON sp.student_id = {studentId}
            WHERE b.points_threshold <= sp.total_points
              AND NOT EXISTS (
                  SELECT 1 FROM ""STUDENT_BADGES"" sb
                  WHERE sb.student_id = {studentId} AND sb.badge_id = b.badge_id);", ct);
    }
}
