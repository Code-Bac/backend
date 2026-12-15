using CodeBac.Domain.Enums;

namespace CodeBac.Application.Services;

public sealed record LessonCompletionEvaluation(
    ProgressStatus Status,
    decimal CompletionPercentage,
    bool ShouldAwardLessonBonus);

/// <summary>
/// Pure rule evaluator for §9.1 lesson completion and points eligibility.
/// </summary>
public static class LessonCompletionCalculator
{
    /// <summary>
    /// Computes lesson progress status, percentage, and bonus eligibility from the derived
    /// states of every non-deleted exercise in the lesson.
    /// </summary>
    public static LessonCompletionEvaluation Evaluate(IReadOnlyCollection<ExerciseState> exerciseStates)
    {
        if (exerciseStates.Count == 0)
        {
            return new LessonCompletionEvaluation(ProgressStatus.Completed, 100.0m, ShouldAwardLessonBonus: true);
        }

        var solvedCount = 0;
        var finishedCount = 0;

        foreach (var state in exerciseStates)
        {
            if (state == ExerciseState.Solved)
            {
                solvedCount++;
                finishedCount++;
            }
            else if (state == ExerciseState.Attempted)
            {
                finishedCount++;
            }
        }

        if (finishedCount >= exerciseStates.Count)
        {
            var allSolved = solvedCount == exerciseStates.Count;
            return new LessonCompletionEvaluation(ProgressStatus.Completed, 100.0m, ShouldAwardLessonBonus: allSolved);
        }

        var percentage = Math.Round(solvedCount * 100.0m / exerciseStates.Count, 1);
        return new LessonCompletionEvaluation(ProgressStatus.InProgress, percentage, ShouldAwardLessonBonus: false);
    }
}

