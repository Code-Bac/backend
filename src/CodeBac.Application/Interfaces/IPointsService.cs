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
}

