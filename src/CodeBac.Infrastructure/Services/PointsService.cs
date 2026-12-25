using System.Data;
using CodeBac.Application.Interfaces;
using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CodeBac.Infrastructure.Services;

/// <summary>
/// Ledger-backed points service guarded by <c>UNIQUE (student_id, reason)</c> on
/// <c>POINTS_TRANSACTIONS</c>, atomic balance updates, and milestone badge grants.
/// </summary>
public sealed class PointsService : IPointsService
{
    private readonly CodeBacDbContext _db;
    private readonly ILogger<PointsService> _logger;

    public PointsService(CodeBacDbContext db, ILogger<PointsService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public Task<int> AwardOnceAsync(
        Guid studentId,
        int points,
        string reason,
        DateTime now,
        CancellationToken ct = default) =>
        AwardBatchOnceAsync(studentId, [(points, reason)], now, ct);

    public async Task<int> AwardBatchOnceAsync(
        Guid studentId,
        IReadOnlyCollection<(int Points, string Reason)> awards,
        DateTime now,
        CancellationToken ct = default)
    {
        if (awards.Count == 0)
        {
            return 0;
        }

        // Guarantee ledger insert + total_points update + badge grant execute atomically
        // even when a caller invokes IPointsService outside an ambient transaction.
        var ownsTransaction = _db.Database.CurrentTransaction is null;
        await using var ownedTx = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)
            : null;

        var totalAwarded = 0;
        var awardedCount = 0;
        foreach (var (points, reason) in awards)
        {
            if (points <= 0)
            {
                continue;
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(reason);

            var rowsInserted = await _db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO ""POINTS_TRANSACTIONS"" (transaction_id, student_id, points, reason, created_at)
                VALUES ({Guid.NewGuid()}, {studentId}, {points}, {reason}, {now})
                ON CONFLICT (student_id, reason) DO NOTHING;", ct);

            if (rowsInserted > 0)
            {
                totalAwarded += rowsInserted * points;
                awardedCount += rowsInserted;
            }
        }

        var badgesGranted = 0;
        if (totalAwarded > 0)
        {
            await _db.Database.ExecuteSqlInterpolatedAsync($@"
                UPDATE ""STUDENT_PROFILES""
                SET total_points = total_points + {totalAwarded}
                WHERE student_id = {studentId};", ct);

            badgesGranted = await AwardMilestoneBadgesAsync(_db, studentId, now, ct);
        }

        if (ownedTx is not null)
        {
            await ownedTx.CommitAsync(ct);

            if (totalAwarded > 0)
            {
                _logger.LogInformation(
                    "Points {Event}: awarded {PointsAwarded} points to student {StudentId} for {AwardCount} reason(s) from {Source}; badgesGranted={BadgesGranted}.",
                    "awarded",
                    totalAwarded,
                    studentId,
                    awardedCount,
                    "points_service",
                    badgesGranted);
            }
        }

        return totalAwarded;
    }

    public static void LogAwarded(
        ILogger logger,
        Guid studentId,
        int pointsAwarded,
        string source)
    {
        if (pointsAwarded <= 0)
        {
            return;
        }

        logger.LogInformation(
            "Points {Event}: awarded {PointsAwarded} points to student {StudentId} from {Source}.",
            "awarded",
            pointsAwarded,
            studentId,
            source);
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
                  WHERE sb.student_id = {studentId} AND sb.badge_id = b.badge_id)
            ON CONFLICT (student_id, badge_id) DO NOTHING;", ct);
    }
}

