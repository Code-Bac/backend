using System.ComponentModel.DataAnnotations;

namespace CodeBac.Application.Options;

/// <summary>
/// Assessment engine settings (Sprint 4). Values live in appsettings.json under "Assessments"
/// so thresholds can be changed without a code deployment.
/// </summary>
public class AssessmentOptions
{
    public const string SectionName = "Assessments";

    public QuizOptions Quiz { get; set; } = new();
    public WeakTopicOptions WeakTopics { get; set; } = new();
}

public class QuizOptions : IValidatableObject
{
    /// <summary>Enables the adaptive question-selection engine. Default: true.</summary>
    public bool IsAdaptive { get; set; } = true;

    [Range(1, 240)]
    public int DurationMinutes { get; set; } = 15;

    [Range(0, 60)]
    public int GracePeriodMinutes { get; set; } = 2;

    [Range(1, 20)]
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Minimum questions per difficulty tier required before adaptive mode activates.</summary>
    [Range(1, 100)]
    public int MinimumBankPerTier { get; set; } = 5;

    public Dictionary<string, int> PointsPerDifficulty { get; set; } = new()
    {
        ["Easy"] = 3,
        ["Medium"] = 5,
        ["Hard"] = 8
    };

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var tier in new[] { "Easy", "Medium", "Hard" })
        {
            if (!PointsPerDifficulty.TryGetValue(tier, out var points) || points <= 0)
            {
                yield return new ValidationResult(
                    $"Assessments:Quiz:PointsPerDifficulty must define a positive value for '{tier}'.",
                    [nameof(PointsPerDifficulty)]);
            }
        }

        if (GracePeriodMinutes > DurationMinutes)
        {
            yield return new ValidationResult(
                "Assessments:Quiz:GracePeriodMinutes cannot exceed DurationMinutes.",
                [nameof(GracePeriodMinutes)]);
        }
    }

    public int GetPoints(string? difficulty)
    {
        if (string.IsNullOrWhiteSpace(difficulty))
            return PointsPerDifficulty["Medium"];

        return PointsPerDifficulty.TryGetValue(difficulty, out var points)
            ? points
            : PointsPerDifficulty["Medium"];
    }
}

public class WeakTopicOptions : IValidatableObject
{
    /// <summary>
    /// Minimum number of answered questions in a unit/lesson before its error rate is
    /// considered meaningful (Q4: Option A, default 5).
    /// </summary>
    [Range(1, 50)]
    public int MinimumSampleSize { get; set; } = 5;

    /// <summary>Error-rate cutoff above which a unit/lesson is flagged as a weak topic (default 0.40).</summary>
    [Range(0.0, 1.0)]
    public double ErrorRateThreshold { get; set; } = 0.40;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ErrorRateThreshold is <= 0.0 or > 1.0)
        {
            yield return new ValidationResult(
                "Assessments:WeakTopics:ErrorRateThreshold must be greater than 0 and at most 1.",
                [nameof(ErrorRateThreshold)]);
        }
    }
}
