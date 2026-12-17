namespace CodeBac.Application.DTOs.Ai;

/// <summary>
/// One persisted Socratic tutor exchange returned by <c>GET /api/v1/ai/tutor/history</c>.
/// Contains no PII or internal prompt text.
/// </summary>
public record TutorHistoryItemDto(
    Guid InteractionId,
    Guid? LessonId,
    string Prompt,
    string Response,
    IReadOnlyList<TutorSourceDto> Sources,
    bool OutOfScope,
    DateTime CreatedAt);

