namespace CodeBac.Application.Common;

/// <summary>
/// Normalizes optional difficulty values on read DTOs without inventing defaults for missing data.
/// </summary>
public static class DifficultyNormalizer
{
    public static string? NormalizeOptional(string? difficulty)
    {
        if (string.IsNullOrWhiteSpace(difficulty))
        {
            return null;
        }

        var trimmed = difficulty.Trim();
        return trimmed.ToLowerInvariant() switch
        {
            "easy" => "Easy",
            "medium" => "Medium",
            "hard" => "Hard",
            _ => trimmed
        };
    }
}

