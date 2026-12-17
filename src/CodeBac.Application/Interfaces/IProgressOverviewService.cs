using CodeBac.Application.DTOs.Progress;

namespace CodeBac.Application.Interfaces;

/// <summary>
/// Aggregates a student's canonical progress overview (overall, per-unit, points, streak, and badges).
/// </summary>
public interface IProgressOverviewService
{
    Task<ProgressOverviewDto> GetOverviewAsync(Guid studentId, CancellationToken ct = default);
}

