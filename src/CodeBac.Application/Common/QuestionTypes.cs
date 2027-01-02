namespace CodeBac.Application.Common;

/// <summary>
/// Canonical question type names and normalization helper shared across
/// AI question generation, admin revision snapshots, and bank importers.
/// </summary>
public static class QuestionTypes
{
    public const string MultipleChoice = "MultipleChoice";
    public const string TrueFalse = "TrueFalse";

    public static string Normalize(string? rawType)
    {
        return TryNormalize(rawType, out var normalized) ? normalized : MultipleChoice;
    }

    public static bool TryNormalize(string? rawType, out string normalized)
    {
        var trimmed = rawType?.Trim();
        if (string.Equals(trimmed, TrueFalse, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "true_false", StringComparison.OrdinalIgnoreCase))
        {
            normalized = TrueFalse;
            return true;
        }

        if (string.Equals(trimmed, MultipleChoice, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "mcq", StringComparison.OrdinalIgnoreCase))
        {
            normalized = MultipleChoice;
            return true;
        }

        normalized = MultipleChoice;
        return false;
    }
}

