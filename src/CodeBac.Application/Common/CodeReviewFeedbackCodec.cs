using System.Text.Json;
using CodeBac.Application.DTOs.Ai;

namespace CodeBac.Application.Common;

public sealed record DecodedCodeReviewFeedback(
    string Feedback,
    bool? LooksCorrect = null,
    IReadOnlyList<CodeReviewSuggestionDto>? Suggestions = null,
    string? SyntaxError = null);

/// <summary>
/// Serializes and parses structured AI code-review payloads stored in
/// <c>EXERCISE_SUBMISSIONS.ai_feedback</c> while preserving full backwards
/// compatibility with legacy plain-text feedback rows.
/// </summary>
public static class CodeReviewFeedbackCodec
{
    public static string? Serialize(CodeReviewResponseDto review)
    {
        var feedback = review.Feedback?.Trim();
        if (string.IsNullOrEmpty(feedback))
        {
            return null;
        }

        var suggestions = NormalizeSuggestions(review.Suggestions);
        var syntaxError = string.IsNullOrWhiteSpace(review.SyntaxError)
            ? null
            : review.SyntaxError.Trim();

        if (review.LooksCorrect is null && suggestions is null && syntaxError is null)
        {
            return feedback;
        }

        var payload = new StoredCodeReviewPayload(feedback, review.LooksCorrect, suggestions, syntaxError);
        return JsonSerializer.Serialize(payload, CodeBacJsonOptions.Default);
    }

    public static DecodedCodeReviewFeedback? Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (raw.AsSpan().TrimStart().StartsWith("{"))
        {
            try
            {
                var payload = JsonSerializer.Deserialize<StoredCodeReviewPayload>(raw, CodeBacJsonOptions.Default);
                if (payload is not null && !string.IsNullOrWhiteSpace(payload.Feedback))
                {
                    var suggestions = NormalizeSuggestions(payload.Suggestions);
                    var syntaxError = string.IsNullOrWhiteSpace(payload.SyntaxError)
                        ? null
                        : payload.SyntaxError.Trim();

                    return new DecodedCodeReviewFeedback(
                        payload.Feedback.Trim(),
                        payload.LooksCorrect,
                        suggestions,
                        syntaxError);
                }
            }
            catch (JsonException)
            {
                // Fall back to treating malformed/non-envelope text as legacy plain-text feedback.
            }
        }

        return new DecodedCodeReviewFeedback(raw);
    }

    private static IReadOnlyList<CodeReviewSuggestionDto>? NormalizeSuggestions(
        IReadOnlyList<CodeReviewSuggestionDto>? raw)
    {
        if (raw is null || raw.Count == 0)
        {
            return null;
        }

        var normalized = new List<CodeReviewSuggestionDto>(raw.Count);
        foreach (var item in raw)
        {
            if (item is null ||
                string.IsNullOrWhiteSpace(item.Title) ||
                string.IsNullOrWhiteSpace(item.Why))
            {
                continue;
            }

            var example = string.IsNullOrWhiteSpace(item.Example)
                ? null
                : item.Example.Trim('\r', '\n');

            normalized.Add(new CodeReviewSuggestionDto(
                item.Title.Trim(),
                item.Why.Trim(),
                example));
        }

        return normalized.Count == 0 ? null : normalized;
    }

    private sealed record StoredCodeReviewPayload(
        string? Feedback,
        bool? LooksCorrect,
        IReadOnlyList<CodeReviewSuggestionDto>? Suggestions,
        string? SyntaxError);
}

