namespace CodeBac.Application.DTOs.Review;

/// <summary>Body of <c>POST /api/v1/admin/ai/generate-questions</c>.</summary>
public record GenerateQuestionsRequest(
    Guid LessonId,
    int Count = 5,
    string? Difficulty = null,
    int? McqCount = null,
    int? TrueFalseCount = null);

/// <summary>Response of the admin AI question-generation endpoint.</summary>
public record GeneratedQuestionsResponse(
    Guid LessonId,
    int RequestedCount,
    int RevisionsCreated,
    IReadOnlyList<Guid> RevisionIds);

/// <summary>Body of <c>POST /api/v1/admin/ai/generate-summary</c>.</summary>
public record GenerateSummaryRequest(
    Guid LessonId,
    int StartPage,
    int EndPage,
    string? PdfFile = null,
    bool IncludeGlossary = false);

/// <summary>Response of the admin AI lesson-summary generation endpoint.</summary>
public record GeneratedSummaryResponse(
    Guid LessonId,
    Guid SummaryRevisionId,
    IReadOnlyList<Guid> GlossaryRevisionIds);
