namespace CodeBac.Application.DTOs.Review;

/// <summary>One AI-generated question awaiting reviewer approval (Task BE-18 pipeline).</summary>
public record GeneratedQuestionDto(
    string QuestionText,
    string Difficulty,
    IReadOnlyList<string> Options,
    int CorrectIndex,
    string? Explanation);

/// <summary>Body of <c>POST /api/v1/admin/ai/generate-questions</c>.</summary>
public record GenerateQuestionsRequest(Guid LessonId, int Count = 5, string? Difficulty = null);

/// <summary>Response of the admin AI question-generation endpoint.</summary>
public record GeneratedQuestionsResponse(
    Guid LessonId,
    int RequestedCount,
    int RevisionsCreated,
    IReadOnlyList<Guid> RevisionIds);
