namespace CodeBac.Application.Services;

public sealed record QuizScoreEvaluation(
    decimal CountedScore,
    string ScorePolicy,
    bool IsCurrentAttemptCounted);

/// <summary>
/// Pure rule evaluator for quiz score policies (<c>Highest</c> vs <c>Latest</c>).
/// </summary>
public static class QuizScorePolicyCalculator
{
    public const string HighestPolicy = "Highest";
    public const string LatestPolicy = "Latest";

    public static string NormalizePolicy(string? scorePolicy) =>
        string.Equals(scorePolicy, LatestPolicy, StringComparison.OrdinalIgnoreCase)
            ? LatestPolicy
            : HighestPolicy;

    public static QuizScoreEvaluation Evaluate(
        string? scorePolicy,
        IReadOnlyCollection<decimal> completedScores,
        decimal currentAttemptScore)
    {
        var normalized = NormalizePolicy(scorePolicy);
        if (normalized == LatestPolicy)
        {
            return new QuizScoreEvaluation(
                CountedScore: currentAttemptScore,
                ScorePolicy: LatestPolicy,
                IsCurrentAttemptCounted: true);
        }

        var highestScore = completedScores.Count > 0
            ? Math.Max(completedScores.Max(), currentAttemptScore)
            : currentAttemptScore;

        return new QuizScoreEvaluation(
            CountedScore: highestScore,
            ScorePolicy: HighestPolicy,
            IsCurrentAttemptCounted: currentAttemptScore >= highestScore);
    }
}

