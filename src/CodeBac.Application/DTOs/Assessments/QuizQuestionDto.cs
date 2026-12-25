namespace CodeBac.Application.DTOs.Assessments;

/// <summary>
/// A question as presented to the student. Correctness flags and explanations are
/// deliberately absent; option order is randomized per request.
/// </summary>
public record QuizQuestionDto(
    Guid QuestionId,
    string Text,
    string? Difficulty,
    int OrderIndex,
    IReadOnlyList<AnswerOptionDto> Options,
    Guid? SelectedOptionId = null,
    string? TextbookReference = null);
