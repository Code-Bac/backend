using CodeBac.Domain.Common;
using CodeBac.Domain.Enums;

namespace CodeBac.Domain.Entities;

public class Exercise : SoftDeletableEntity
{
    public const int MaxAttempts = 5;

    public Guid LessonId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? StarterCode { get; set; }
    public string SolutionCode { get; set; } = string.Empty;
    public string? Difficulty { get; set; }
    public int OrderIndex { get; set; }

    // Navigation
    public Lesson Lesson { get; set; } = null!;
    public ICollection<ExerciseTestCase> TestCases { get; set; } = [];
    public ICollection<Hint> Hints { get; set; } = [];
    public ICollection<ExerciseSubmission> Submissions { get; set; } = [];

    /// <summary>
    /// Derives the exercise state for a student. Once any submission is correct,
    /// <see cref="ExerciseState.Solved"/> is locked and subsequent failures do not alter it.
    /// </summary>
    public static ExerciseState DeriveState(int consumedAttempts, bool hasCorrectSubmission)
    {
        if (hasCorrectSubmission)
        {
            return ExerciseState.Solved;
        }

        if (consumedAttempts >= MaxAttempts)
        {
            return ExerciseState.Attempted;
        }

        return consumedAttempts > 0
            ? ExerciseState.InProgress
            : ExerciseState.NotStarted;
    }

    public static ExerciseState DeriveState(IEnumerable<ExerciseSubmission> submissions)
    {
        var consumed = 0;
        var hasCorrect = false;

        foreach (var sub in submissions)
        {
            if (sub.AttemptNumber is null)
            {
                continue;
            }

            consumed++;
            if (sub.IsCorrect)
            {
                hasCorrect = true;
            }
        }

        return DeriveState(consumed, hasCorrect);
    }

    public static bool IsSolutionUnlocked(ExerciseState state) =>
        state is ExerciseState.Solved or ExerciseState.Attempted;
}
