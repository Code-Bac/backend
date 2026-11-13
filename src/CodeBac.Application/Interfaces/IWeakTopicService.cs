using CodeBac.Application.DTOs.Progress;

namespace CodeBac.Application.Interfaces;

/// <summary>
/// Weak-topic diagnostic calculator (Task BE-12): aggregates the student's submitted quiz
/// answers per lesson and flags lessons whose error rate crosses the configured threshold.
/// </summary>
public interface IWeakTopicService
{
    /// <summary>Returns the student's weak topics, most severe first.</summary>
    Task<IReadOnlyList<WeakTopicDto>> GetWeakTopicsAsync(Guid studentId, CancellationToken ct = default);
}
