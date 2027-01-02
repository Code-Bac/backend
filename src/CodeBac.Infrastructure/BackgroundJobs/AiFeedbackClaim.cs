using CodeBac.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.Infrastructure.BackgroundJobs;

/// <summary>
/// Atomic claim step for <see cref="AiFeedbackWorker"/>.
/// </summary>
/// <remarks>
/// The claim has to be a single data-modifying statement (<c>UPDATE ... RETURNING</c>).
/// It is deliberately kept separate from the row load: EF cannot compose a projection or
/// an <c>Include()</c> over a data-modifying statement, because doing so wraps the
/// <c>UPDATE</c> in a <c>FROM</c> subquery, which Postgres rejects with
/// <c>syntax error at or near "UPDATE"</c>.
/// </remarks>
public static class AiFeedbackClaim
{
    /// <summary>
    /// Marks the oldest claimable submission as <c>PROCESSING</c> under
    /// <paramref name="workerToken"/> and returns its id, or <c>null</c> when no job is
    /// available. Uses <c>FOR UPDATE SKIP LOCKED</c> so concurrent workers never claim
    /// the same row.
    /// </summary>
    public static async Task<Guid?> ClaimNextAsync(
        CodeBacDbContext db,
        Guid workerToken,
        TimeSpan leaseDuration,
        CancellationToken ct = default)
    {
        var claimedIds = await db.Database
            .SqlQuery<Guid>($@"
                WITH candidate AS (
                    SELECT submission_id FROM ""EXERCISE_SUBMISSIONS""
                    WHERE (ai_feedback = 'PENDING' OR (ai_feedback = 'PROCESSING' AND ai_lease_until < NOW()))
                      AND status = 'Completed' AND ai_retry_count < 3
                    ORDER BY submitted_at ASC LIMIT 1 FOR UPDATE SKIP LOCKED
                )
                UPDATE ""EXERCISE_SUBMISSIONS"" s
                SET ai_feedback = 'PROCESSING',
                    ai_lease_token = {workerToken},
                    ai_lease_until = NOW() + {leaseDuration},
                    ai_retry_count = s.ai_retry_count + 1
                FROM candidate
                WHERE s.submission_id = candidate.submission_id
                RETURNING s.submission_id")
            .ToListAsync(ct);

        return claimedIds.Count == 0 ? null : claimedIds[0];
    }

    /// <summary>
    /// Marks lease-expired <c>PROCESSING</c> jobs that have already exhausted retries
    /// as <c>FEEDBACK_UNAVAILABLE</c> so they do not remain stuck forever.
    /// </summary>
    public static Task<int> FailExhaustedProcessingAsync(
        CodeBacDbContext db,
        CancellationToken ct = default) =>
        db.Database.ExecuteSqlInterpolatedAsync($@"
            UPDATE ""EXERCISE_SUBMISSIONS""
            SET ai_feedback = 'FEEDBACK_UNAVAILABLE',
                ai_lease_token = NULL,
                ai_lease_until = NULL
            WHERE ai_feedback = 'PROCESSING'
              AND ai_lease_until < NOW()
              AND ai_retry_count >= 3;", ct);
}
