using CodeBac.Domain.Enums;

namespace CodeBac.Application.Interfaces;

public sealed record LessonProgressResult(
    ProgressStatus Status,
    decimal CompletionPercentage,
    int PointsAwarded);

/// <summary>
/// Single source of truth for evaluating and persisting lesson completion,
/// progression unlocking, and the +10 lesson completion bonus.
/// </summary>
public interface ILessonCompletionService
{
    /// <summary>
    /// Re-evaluates lesson progress after a consumed exercise attempt inside the caller's
    /// open transaction. Marks the lesson <see cref="ProgressStatus.Completed"/> once every
    /// non-deleted exercise is <see cref="ExerciseState.Solved"/> or
    /// <see cref="ExerciseState.Attempted"/>, and awards the +10 lesson bonus only when
    /// every non-deleted exercise is <see cref="ExerciseState.Solved"/>.
    /// </summary>
    Task<LessonProgressResult?> SyncAfterExerciseSubmissionAsync(
        Guid studentId,
        Guid exerciseId,
        DateTime now,
        CancellationToken ct = default);

    /// <summary>
    /// Updates manual progress for lessons with zero non-deleted exercises and awards
    /// the +10 completion bonus once when transitioning to <see cref="ProgressStatus.Completed"/>.
    /// </summary>
    Task<LessonProgressResult> UpdateManualLessonProgressAsync(
        Guid studentId,
        Guid lessonId,
        ProgressStatus targetStatus,
        DateTime now,
        CancellationToken ct = default);
}

