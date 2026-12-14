using System.Text.Json.Serialization;

namespace CodeBac.Application.DTOs.Ai;

/// <summary>
/// Body of <c>POST /api/v1/ai/tutor</c> (Task BE-13). <c>LessonId</c> optionally scopes the
/// question to a lesson; when omitted the tutor answers with platform-wide context.
/// </summary>
public record TutorQueryRequest(string Query, Guid? LessonId);

/// <summary>
/// Response of <c>POST /api/v1/ai/tutor</c> and <see cref="Interfaces.IAiService.AskTutorAsync"/>.
/// </summary>
public record TutorResponseDto
{
    [JsonConstructor]
    public TutorResponseDto(
        string answer,
        IReadOnlyList<string> citations,
        IReadOnlyList<TutorSourceDto>? sources = null,
        bool outOfScope = false)
    {
        Answer = answer;
        Citations = citations ?? [];
        Sources = sources ?? [];
        OutOfScope = outOfScope;
    }

    public string Answer { get; init; }
    public IReadOnlyList<string> Citations { get; init; }
    public IReadOnlyList<TutorSourceDto> Sources { get; init; }
    public bool OutOfScope { get; init; }
}
