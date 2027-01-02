using System.Text;

namespace CodeBac.Application.Common;

/// <summary>
/// Detects fenced/indented code blocks or normalized matches of protected exercise solutions
/// inside AI-generated tutor, hint, or failed-submission review responses.
/// </summary>
public static class SolutionLeakGuard
{
    public const int MinimumSolutionLength = 8;

    public static bool ContainsBlockedSolution(string text, IReadOnlyList<string> protectedSolutions)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        // Block backtick fences, tilde fences, and multi-line 4-space indented code blocks.
        if (text.Contains("```", StringComparison.Ordinal) ||
            text.Contains("~~~", StringComparison.Ordinal) ||
            HasIndentedCodeBlock(text))
        {
            return true;
        }

        if (protectedSolutions.Count == 0)
        {
            return false;
        }

        var normalizedText = NormalizeCode(text);
        var compactText = NormalizeCompact(text);
        foreach (var solution in protectedSolutions)
        {
            if (string.IsNullOrWhiteSpace(solution))
            {
                continue;
            }

            var normalizedSolution = NormalizeCode(solution);
            if (normalizedSolution.Length >= MinimumSolutionLength &&
                normalizedText.Contains(normalizedSolution, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var compactSolution = NormalizeCompact(solution);
            if (compactSolution.Length >= MinimumSolutionLength &&
                compactText.Contains(compactSolution, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasIndentedCodeBlock(string text)
    {
        var indentedCodeLines = 0;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if ((line.StartsWith("    ", StringComparison.Ordinal) || line.StartsWith('\t')) &&
                !string.IsNullOrWhiteSpace(line))
            {
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("def ", StringComparison.Ordinal) ||
                    trimmed.StartsWith("for ", StringComparison.Ordinal) ||
                    trimmed.StartsWith("while ", StringComparison.Ordinal) ||
                    trimmed.StartsWith("if ", StringComparison.Ordinal) ||
                    trimmed.StartsWith("return ", StringComparison.Ordinal) ||
                    trimmed.StartsWith("print(", StringComparison.Ordinal) ||
                    trimmed.StartsWith("import ", StringComparison.Ordinal) ||
                    trimmed.Contains('=', StringComparison.Ordinal))
                {
                    indentedCodeLines++;
                    if (indentedCodeLines >= 2)
                    {
                        return true;
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(line))
            {
                indentedCodeLines = 0;
            }
        }

        return false;
    }

    private static string NormalizeCode(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// Strips whitespace and normalizes single/double quotes so trivial formatting tweaks
    /// (e.g., <c>a=b</c> vs <c>a = b</c>, <c>'x'</c> vs <c>"x"</c>) still match.
    /// </summary>
    private static string NormalizeCompact(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                continue;
            }
            sb.Append(ch == '\'' ? '"' : ch);
        }

        return sb.ToString();
    }
}
