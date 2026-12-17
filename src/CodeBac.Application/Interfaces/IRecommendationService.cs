using CodeBac.Application.DTOs.Progress;

namespace CodeBac.Application.Interfaces;

/// <summary>
/// Deterministic, backend-only learning recommendation service (Task D1).
/// Computes weak topics via <see cref="IWeakTopicService"/> and ranks candidate lessons
/// without calling any external AI model.
/// </summary>
public interface IRecommendationService
{
    /// <summary>
    /// Recomputes and atomically persists the student's ranked recommendations in
    /// <c>LEARNING_RECOMMENDATIONS</c>, excluding completed lessons and preventing duplicates.
    /// </summary>
    Task<IReadOnlyList<RecommendationDto>> RefreshRecommendationsAsync(
        Guid studentId,
        CancellationToken ct = default);
}

