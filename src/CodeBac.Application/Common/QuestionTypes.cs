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
        var trimmed = rawType?.Trim();
        return string.Equals(trimmed, TrueFalse, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "true_false", StringComparison.OrdinalIgnoreCase)
            ? TrueFalse
            : MultipleChoice;
    }
}

