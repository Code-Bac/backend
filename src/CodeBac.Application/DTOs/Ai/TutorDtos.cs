using System.Text.Json.Serialization;

namespace CodeBac.Application.DTOs.Ai;

/// <summary>Canonical modes accepted by <c>POST /api/v1/ai/tutor</c> (D2 / D6).</summary>
public static class TutorModes
{
    public const string Tutor = "tutor";
    public const string Solver = "solver";
}

/// <summary>
/// Body of <c>POST /api/v1/ai/tutor</c> (Task BE-13 / D2 / D6).
/// <c>LessonId</c> optionally scopes the question to a lesson; <c>Language</c> accepts <c>"ar"</c> (default) or <c>"en"</c>;
/// <c>Mode</c> accepts <c>"tutor"</c> (default) or <c>"solver"</c> for Socratic step-by-step guidance;
/// <c>ExerciseId</c> optionally scopes solver mode to an exercise so full solutions are never revealed before an attempt.
/// </summary>
public record TutorQueryRequest(
    string Query,
    Guid? LessonId = null,
    string? Language = null,
    string? Mode = null,
    Guid? ExerciseId = null,
    string? SelectedText = null);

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
        bool outOfScope = false,
        string mode = TutorModes.Tutor)
    {
        Answer = answer;
        Citations = citations ?? [];
        Sources = sources ?? [];
        OutOfScope = outOfScope;
        Mode = string.IsNullOrWhiteSpace(mode) ? TutorModes.Tutor : mode;
    }

    public string Answer { get; init; }
    public IReadOnlyList<string> Citations { get; init; }
    public IReadOnlyList<TutorSourceDto> Sources { get; init; }
    public bool OutOfScope { get; init; }
    public string Mode { get; init; }
}
