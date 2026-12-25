namespace CodeBac.Application.DTOs.Ai;

public record TutorHistoryMessageDto(string Role, string Content);

/// <summary>Request payload sent to <c>POST /tutor/ask</c> on <c>codebac-ai</c>.</summary>
public record TutorRequestDto(
    string Message,
    IReadOnlyList<TutorHistoryMessageDto> History,
    IReadOnlyList<string> WeakTopics,
    Guid? LessonId = null,
    string Language = "ar",
    string Mode = TutorModes.Tutor,
    bool AllowFullSolution = false,
    string? LessonName = null,
    string? SelectedText = null);

/// <summary>Grounding source returned by the RAG Tutor.</summary>
public record TutorSourceDto(string SourceType, string SourceId, string Title);

/// <summary>Lesson metadata returned by <c>GET /lessons</c> on <c>codebac-ai</c>.</summary>
public record IndexedLessonDto(string LessonId, string Title, string? UnitTitle = null);

public record IndexedLessonsResponseDto(IReadOnlyList<IndexedLessonDto> Lessons);

/// <summary>Request payload for <c>POST /internal/hint</c>.</summary>
public record HintRequestDto(
    string ExerciseStatement,
    string? SourceCode,
    int HintNumber,
    string Language = "python",
    string ReplyLanguage = "ar");

public record HintResponseDto(string Hint, bool IsFallback = false);

public record CodeReviewTestResultDto(
    string? Input,
    string ExecutionStatus,
    bool Passed,
    bool IsHidden);

/// <summary>One structured improvement suggestion returned by AI code review.</summary>
public record CodeReviewSuggestionDto(
    string Title,
    string Why,
    string? Example = null);

/// <summary>Request payload for <c>POST /internal/code-review</c>.</summary>
public record CodeReviewRequestDto(
    string ExerciseStatement,
    string Language,
    string SourceCode,
    IReadOnlyList<CodeReviewTestResultDto> TestResults,
    string ReplyLanguage = "ar");

public record CodeReviewResponseDto(
    string Feedback,
    bool? LooksCorrect = null,
    IReadOnlyList<CodeReviewSuggestionDto>? Suggestions = null,
    string? SyntaxError = null);

/// <summary>Request payload for <c>POST /internal/generate-questions</c>.</summary>
public record GenerateQuestionsRequestDto(
    Guid LessonId,
    int Count,
    string? Difficulty = null,
    string? Context = null,
    int? McqCount = null,
    int? TrueFalseCount = null);

/// <summary>One AI-generated question awaiting reviewer approval.</summary>
public record GeneratedQuestionDto(
    string QuestionText,
    string Difficulty,
    IReadOnlyList<string> Options,
    int CorrectIndex,
    string? Explanation,
    string QuestionType = "MultipleChoice");

/// <summary>Request payload for <c>POST /internal/index</c>.</summary>
public record IndexContentRequestDto(
    string SourceType,
    string SourceId,
    string Text,
    IReadOnlyDictionary<string, string>? Metadata = null);

public record IndexContentResponseDto(int ChunksIndexed);

/// <summary>Request payload for <c>POST /internal/summarize-pdf</c>.</summary>
public record SummarizeLessonRequestDto(
    string Unit,
    string LessonTitle,
    int StartPage,
    int EndPage,
    string? Subject = null,
    string? PdfFile = null);

public record SummaryConceptDto(string Term, string Definition);

public record SummarizeLessonResponseDto(
    string LessonTitle,
    string Summary,
    IReadOnlyList<string> MainPoints,
    IReadOnlyList<SummaryConceptDto> KeyConcepts);

public record AiHealthResponseDto(bool Ok);

