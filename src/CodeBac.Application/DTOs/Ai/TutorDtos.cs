namespace CodeBac.Application.DTOs.Ai;

/// <summary>
/// Body of <c>POST /api/v1/ai/tutor</c> (Task BE-13). <c>LessonId</c> optionally scopes the
/// question to a lesson; when omitted the tutor answers with platform-wide context.
/// </summary>
public record TutorQueryRequest(string Query, Guid? LessonId);

/// <summary>Response of <c>POST /api/v1/ai/tutor</c>: Socratic answer with citation links.</summary>
public record TutorResponseDto(string Answer, IReadOnlyList<string> Citations);
