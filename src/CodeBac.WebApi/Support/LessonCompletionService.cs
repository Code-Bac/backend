using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Support;

/// <summary>
/// Single source of truth for the +10 lesson completion bonus.
/// Shared by the manual (no-exercise) path in <c>LessonsController</c> and the
/// exercise-driven path in <c>ExercisesController</c>, so the bonus is identical
/// regardless of how a lesson is completed (Q1 decision, option A1).
/// </summary>
public static class LessonCompletionService
{
    public const int LessonCompletionPoints = 10;

    /// <summary>
    /// Atomically awards the lesson bonus once per student/lesson. Safe to call from
    /// concurrent or retried requests: the ledger's
    /// <c>UNIQUE (student_id, reason)</c> constraint makes the insert idempotent.
    /// </summary>
    /// <returns>The number of points actually awarded (0 if already awarded).</returns>
    public static async Task<int> AwardLessonBonusAsync(
        CodeBacDbContext db,
        Guid studentId,
        Guid lessonId,
        DateTime now,
        CancellationToken ct = default)
    {
        var rowsInserted = await db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO ""POINTS_TRANSACTIONS"" (transaction_id, student_id, points, reason, created_at)
            VALUES ({Guid.NewGuid()}, {studentId}, {LessonCompletionPoints}, {"lesson:" + lessonId}, {now})
            ON CONFLICT (student_id, reason) DO NOTHING;", ct);

        if (rowsInserted == 0)
        {
            return 0;
        }

        await db.Database.ExecuteSqlInterpolatedAsync($@"
            UPDATE ""STUDENT_PROFILES""
            SET total_points = total_points + {LessonCompletionPoints}
            WHERE student_id = {studentId};", ct);

        await MilestoneBadgeService.AwardMilestoneBadgesAsync(db, studentId, now, ct);

        return LessonCompletionPoints;
    }
}
