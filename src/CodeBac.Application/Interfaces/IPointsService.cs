namespace CodeBac.Application.Interfaces;

/// <summary>
/// Idempotent ledger writer for awarding student points and updating milestone badges.
/// </summary>
public interface IPointsService
{
    /// <summary>
    /// Inserts a points ledger entry once per <c>(studentId, reason)</c> inside the active
    /// transaction (if any), increments <c>STUDENT_PROFILES.total_points</c> atomically, and
    /// awards any newly unlocked milestone badges. Returns 0 when already awarded.
    /// </summary>
    Task<int> AwardOnceAsync(
        Guid studentId,
        int points,
        string reason,
        DateTime now,
        CancellationToken ct = default);

    /// <summary>
    /// Atomically awards a batch of idempotent ledger entries for the same student inside the
    /// active transaction, updating <c>STUDENT_PROFILES.total_points</c> and milestone badges once.
    /// </summary>
    Task<int> AwardBatchOnceAsync(
        Guid studentId,
        IReadOnlyCollection<(int Points, string Reason)> awards,
        DateTime now,
        CancellationToken ct = default);
}

