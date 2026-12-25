namespace CodeBac.Application.Common;

/// <summary>
/// Detects code fences or normalized exact matches of protected exercise solutions
/// inside AI-generated tutor or hint responses.
/// </summary>
public static class SolutionLeakGuard
{
    public const int MinimumSolutionLength = 8;

    public static bool ContainsBlockedSolution(string text, IReadOnlyList<string> protectedSolutions)
    {
        if (text.Contains("```", StringComparison.Ordinal))
        {
            return true;
        }

        if (protectedSolutions.Count == 0)
        {
            return false;
        }

        var normalizedText = NormalizeCode(text);
        foreach (var solution in protectedSolutions)
        {
            var normalizedSolution = NormalizeCode(solution);
            if (normalizedSolution.Length >= MinimumSolutionLength &&
                normalizedText.Contains(normalizedSolution, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeCode(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

