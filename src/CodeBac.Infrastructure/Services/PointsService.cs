using CodeBac.Application.Interfaces;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.Services;

/// <summary>
/// Ledger-backed points service guarded by <c>UNIQUE (student_id, reason)</c> on
/// <c>POINTS_TRANSACTIONS</c>, atomic balance updates, and milestone badge grants.
/// </summary>
public sealed class PointsService : IPointsService
{
    private readonly CodeBacDbContext _db;

    public PointsService(CodeBacDbContext db)
    {
        _db = db;
    }

    public async Task<int> AwardOnceAsync(
        Guid studentId,
        int points,
        string reason,
        DateTime now,
        CancellationToken ct = default)
    {
        if (points <= 0)
        {
            return 0;
        }

        var rowsInserted = await _db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO ""POINTS_TRANSACTIONS"" (transaction_id, student_id, points, reason, created_at)
            VALUES ({Guid.NewGuid()}, {studentId}, {points}, {reason}, {now})
            ON CONFLICT (student_id, reason) DO NOTHING;", ct);

        if (rowsInserted == 0)
        {
            return 0;
        }

        await _db.Database.ExecuteSqlInterpolatedAsync($@"
            UPDATE ""STUDENT_PROFILES""
            SET total_points = total_points + {points}
            WHERE student_id = {studentId};", ct);

        await AwardMilestoneBadgesAsync(_db, studentId, now, ct);

        return points;
    }

    public static async Task<int> AwardMilestoneBadgesAsync(
        CodeBacDbContext db,
        Guid studentId,
        DateTime now,
        CancellationToken ct = default)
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

